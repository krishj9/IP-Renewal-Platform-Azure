using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Services;

public sealed record ReconciliationObligationCandidate(
    Guid? RenewalOrderId,
    Guid? PaymentInstructionId,
    Guid? ReceiptDocumentId,
    string ReferenceKey,
    string? BatchNumber,
    long ObligationMinorUnits,
    string Currency);

public sealed record ThreeWayReconciliationOutcome(
    IReadOnlyList<CashReconciliationMatch> Matches,
    IReadOnlyList<SuspenseLedgerEntry> SuspenseEntries,
    IReadOnlyList<Guid> ReconciledRenewalOrderIds,
    IReadOnlyList<(Guid RenewalOrderId, string Reason)> VarianceExceptionOrders);

/// <summary>
/// Pure deterministic 4-pass 3-Way Cash Reconciliation Engine:
///   Pass 1: Exact 1:1 Reference & Minor-Unit Match (Leg 1 == Leg 2 + Leg 3 Receipt present)
///   Pass 2: Exact N:1 Batch Settlement Match (sum(Leg 1_i in Batch) == Leg 2)
///   Pass 3: Bounded FX / Correspondent Wire Fee Tolerance Match (0 < |Leg 2 - Leg 1| <= 2_500L -> VarianceJournalLine)
///   Pass 4: Suspense Account Routing (unmatched bank cash or variance > 2_500L)
/// </summary>
public static class ThreeWayCashReconciliationEngine
{
    public const long MaxBankFeeToleranceMinorUnits = FeeScheduleCalculator.FeeVarianceToleranceMinorUnits; // 2_500L = $25.00

    public static ThreeWayReconciliationOutcome Reconcile(
        Guid tenantId,
        IReadOnlyList<Bai2TransactionLine> bai2Lines,
        IReadOnlyList<ReconciliationObligationCandidate> obligations,
        DateTimeOffset nowUtc)
    {
        var matches = new List<CashReconciliationMatch>();
        var suspenseEntries = new List<SuspenseLedgerEntry>();
        var reconciledOrderIds = new List<Guid>();
        var varianceExceptionOrders = new List<(Guid, string)>();

        var remainingByRef = obligations
            .Where(o => !string.IsNullOrWhiteSpace(o.ReferenceKey))
            .GroupBy(o => o.ReferenceKey.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var remainingByBatch = obligations
            .Where(o => !string.IsNullOrWhiteSpace(o.BatchNumber))
            .GroupBy(o => o.BatchNumber!.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var consumedRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in bai2Lines)
        {
            if (line.MatchStatus != Bai2LineMatchStatus.UNMATCHED)
            {
                continue;
            }

            var custRef = line.CustomerReference.Trim();

            // Pass 1 & Pass 3: 1:1 Reference Match (exact or within <= $25.00 tolerance)
            if (TryFindCandidateByReference(custRef, line.RemittanceText, remainingByRef, consumedRefs, out var candidate))
            {
                var delta = Math.Abs(checked(line.Amount.AmountMinorUnits - candidate.ObligationMinorUnits));

                if (delta == 0)
                {
                    var match = CashReconciliationMatch.Create(
                        tenantId,
                        candidate.RenewalOrderId,
                        candidate.PaymentInstructionId,
                        line.Id,
                        candidate.ReceiptDocumentId,
                        Bai2LineMatchStatus.MATCHED_EXACT_3WAY,
                        candidate.ObligationMinorUnits,
                        line.Amount.AmountMinorUnits,
                        line.Amount.Currency,
                        nowUtc);

                    line.MarkMatchStatus(Bai2LineMatchStatus.MATCHED_EXACT_3WAY);
                    matches.Add(match);
                    consumedRefs.Add(candidate.ReferenceKey);
                    if (candidate.RenewalOrderId.HasValue && candidate.ReceiptDocumentId.HasValue)
                    {
                        reconciledOrderIds.Add(candidate.RenewalOrderId.Value);
                    }

                    continue;
                }

                if (delta <= MaxBankFeeToleranceMinorUnits)
                {
                    var explanation = $"BAI2 bank line {line.BankReference} settled {line.Amount.AmountMinorUnits} vs obligation {candidate.ObligationMinorUnits} (correspondent/FX variance {line.Amount.AmountMinorUnits - candidate.ObligationMinorUnits} minor units within {MaxBankFeeToleranceMinorUnits} tolerance).";
                    var match = CashReconciliationMatch.Create(
                        tenantId,
                        candidate.RenewalOrderId,
                        candidate.PaymentInstructionId,
                        line.Id,
                        candidate.ReceiptDocumentId,
                        Bai2LineMatchStatus.MATCHED_WITH_TOLERANCE_VARIANCE,
                        candidate.ObligationMinorUnits,
                        line.Amount.AmountMinorUnits,
                        line.Amount.Currency,
                        nowUtc,
                        explanation);

                    line.MarkMatchStatus(Bai2LineMatchStatus.MATCHED_WITH_TOLERANCE_VARIANCE);
                    matches.Add(match);
                    consumedRefs.Add(candidate.ReferenceKey);
                    if (candidate.RenewalOrderId.HasValue && candidate.ReceiptDocumentId.HasValue)
                    {
                        reconciledOrderIds.Add(candidate.RenewalOrderId.Value);
                    }

                    continue;
                }

                // Variance exceeds tolerance -> Pass 4 Suspense Variance Hold!
                var reason = $"Cash settlement variance {delta} minor units exceeds {MaxBankFeeToleranceMinorUnits} tolerance on BAI2 ref {line.BankReference}.";
                line.MarkMatchStatus(Bai2LineMatchStatus.ROUTED_TO_SUSPENSE);
                suspenseEntries.Add(SuspenseLedgerEntry.Open(
                    tenantId,
                    line.Id,
                    exceptionTicketId: null,
                    SuspenseEntryType.SUSPENSE_VARIANCE_HOLD,
                    Money.FromMinorUnits(delta, line.Amount.Currency),
                    reason,
                    nowUtc));

                if (candidate.RenewalOrderId.HasValue)
                {
                    varianceExceptionOrders.Add((candidate.RenewalOrderId.Value, reason));
                }

                continue;
            }

            // Pass 2: Exact N:1 Batch Settlement Match
            if (!string.IsNullOrWhiteSpace(custRef) &&
                remainingByBatch.TryGetValue(custRef, out var batchItems))
            {
                var available = batchItems.Where(b => !consumedRefs.Contains(b.ReferenceKey)).ToList();
                var batchSum = available.Aggregate(0L, (acc, item) => checked(acc + item.ObligationMinorUnits));

                if (available.Count > 0 && batchSum == line.Amount.AmountMinorUnits)
                {
                    line.MarkMatchStatus(Bai2LineMatchStatus.MATCHED_BATCH_3WAY);
                    foreach (var item in available)
                    {
                        matches.Add(CashReconciliationMatch.Create(
                            tenantId,
                            item.RenewalOrderId,
                            item.PaymentInstructionId,
                            line.Id,
                            item.ReceiptDocumentId,
                            Bai2LineMatchStatus.MATCHED_BATCH_3WAY,
                            item.ObligationMinorUnits,
                            item.ObligationMinorUnits,
                            line.Amount.Currency,
                            nowUtc));
                        consumedRefs.Add(item.ReferenceKey);
                        if (item.RenewalOrderId.HasValue && item.ReceiptDocumentId.HasValue)
                        {
                            reconciledOrderIds.Add(item.RenewalOrderId.Value);
                        }
                    }

                    continue;
                }
            }

            // Pass 4: Unmatched Bank Cash -> Route to Suspense Account
            var suspenseType = line.Direction == Bai2TransactionDirection.CREDIT
                ? SuspenseEntryType.SUSPENSE_UNAPPLIED_CREDIT
                : SuspenseEntryType.SUSPENSE_UNEXPLAINED_DEBIT;

            line.MarkMatchStatus(Bai2LineMatchStatus.ROUTED_TO_SUSPENSE);
            suspenseEntries.Add(SuspenseLedgerEntry.Open(
                tenantId,
                line.Id,
                exceptionTicketId: null,
                suspenseType,
                line.Amount,
                $"Unmatched BAI2 type {line.TypeCode} ({line.BankReference}): {line.RemittanceText}",
                nowUtc));
        }

        return new ThreeWayReconciliationOutcome(
            matches,
            suspenseEntries,
            reconciledOrderIds.Distinct().ToList(),
            varianceExceptionOrders);
    }

    private static bool TryFindCandidateByReference(
        string customerReference,
        string remittanceText,
        Dictionary<string, ReconciliationObligationCandidate> lookup,
        HashSet<string> consumed,
        out ReconciliationObligationCandidate candidate)
    {
        if (!string.IsNullOrWhiteSpace(customerReference) &&
            !consumed.Contains(customerReference) &&
            lookup.TryGetValue(customerReference, out var direct))
        {
            candidate = direct;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(remittanceText))
        {
            foreach (var kvp in lookup)
            {
                if (!consumed.Contains(kvp.Key) &&
                    remittanceText.Contains(kvp.Key, StringComparison.OrdinalIgnoreCase))
                {
                    candidate = kvp.Value;
                    return true;
                }
            }
        }

        candidate = null!;
        return false;
    }
}
