using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.Services;
using Xunit;

namespace IpPlatform.Payments.UnitTests;

public sealed class ThreeWayCashReconciliationEngineTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 29, 6, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FourPassEngine_HandlesExact_Batch_ToleranceVariance_AndSuspense()
    {
        var tenantId = Guid.CreateVersion7();
        var orderExact = Guid.CreateVersion7();
        var orderTol = Guid.CreateVersion7();
        var orderOver = Guid.CreateVersion7();
        var batchOrder1 = Guid.CreateVersion7();
        var batchOrder2 = Guid.CreateVersion7();
        var receiptId = Guid.CreateVersion7();

        var stmt = Bai2StatementFile.Create(
            tenantId,
            "021000021",
            "IPPLATFORMSVC",
            "BAI2TEST01",
            new DateOnly(2026, 12, 28),
            new string('a', 64),
            openingLedgerMinorUnits: 50_000_000L,
            closingLedgerMinorUnits: 49_000_000L,
            totalCreditsMinorUnits: 0L,
            totalDebitsMinorUnits: 1_000_000L,
            fileControlTotalMinorUnits: 101_000_000L,
            recordCount: 10,
            "USD",
            NowUtc);

        // Pass 1: Exact 1:1 (175,000 == 175,000)
        var lineExact = stmt.AddLine("****7766", "455", Bai2TransactionDirection.DEBIT, Money.Usd(175_000), "BK01", "ord-exact:1", "USPTO");
        // Pass 2: Exact N:1 Batch (200,000 + 150,000 = 350,000)
        var lineBatch = stmt.AddLine("****7766", "455", Bai2TransactionDirection.DEBIT, Money.Usd(350_000), "BK02", "NACH-BATCH-1", "NACHA BATCH");
        // Pass 3: Bounded wire fee tolerance (+1,000 <= 2,500 -> VarianceJournalLine)
        var lineTol = stmt.AddLine("****7766", "495", Bai2TransactionDirection.DEBIT, Money.Usd(176_000), "BK03", "ord-tol:1", "TOKYO WIRE");
        // Pass 4A: Over-tolerance variance (+5,000 > 2,500 -> SUSPENSE_VARIANCE_HOLD)
        var lineOver = stmt.AddLine("****7766", "495", Bai2TransactionDirection.DEBIT, Money.Usd(180_000), "BK04", "ord-over:1", "OVER VAR");
        // Pass 4B: Unmatched bank analysis fee (699, 1,500 -> SUSPENSE_UNEXPLAINED_DEBIT)
        var lineUnmatched = stmt.AddLine("****7766", "699", Bai2TransactionDirection.DEBIT, Money.Usd(1_500), "BK05", "NONEREF", "MONTHLY ANALYSIS CHARGE");

        var obligations = new List<ReconciliationObligationCandidate>
        {
            new(orderExact, null, receiptId, "ord-exact:1", null, 175_000L, "USD"),
            new(batchOrder1, null, receiptId, "ord-b1:1", "NACH-BATCH-1", 200_000L, "USD"),
            new(batchOrder2, null, receiptId, "ord-b2:1", "NACH-BATCH-1", 150_000L, "USD"),
            new(orderTol, null, receiptId, "ord-tol:1", null, 175_000L, "USD"),
            new(orderOver, null, receiptId, "ord-over:1", null, 175_000L, "USD")
        };

        var result = ThreeWayCashReconciliationEngine.Reconcile(tenantId, stmt.Lines.ToList(), obligations, NowUtc);

        Assert.Equal(Bai2LineMatchStatus.MATCHED_EXACT_3WAY, lineExact.MatchStatus);
        Assert.Equal(Bai2LineMatchStatus.MATCHED_BATCH_3WAY, lineBatch.MatchStatus);
        Assert.Equal(Bai2LineMatchStatus.MATCHED_WITH_TOLERANCE_VARIANCE, lineTol.MatchStatus);
        Assert.Equal(Bai2LineMatchStatus.ROUTED_TO_SUSPENSE, lineOver.MatchStatus);
        Assert.Equal(Bai2LineMatchStatus.ROUTED_TO_SUSPENSE, lineUnmatched.MatchStatus);

        Assert.Equal(4, result.Matches.Count); // 1 exact + 2 batch children + 1 tolerance
        var tolMatch = Assert.Single(result.Matches, m => m.MatchMode == Bai2LineMatchStatus.MATCHED_WITH_TOLERANCE_VARIANCE);
        Assert.Equal(1_000L, tolMatch.VarianceMinorUnits);
        Assert.Single(tolMatch.VarianceLines);

        Assert.Equal(4, result.ReconciledRenewalOrderIds.Count);
        Assert.Single(result.VarianceExceptionOrders);
        Assert.Equal(orderOver, result.VarianceExceptionOrders[0].RenewalOrderId);

        Assert.Equal(2, result.SuspenseEntries.Count);
        Assert.Contains(result.SuspenseEntries, s => s.SuspenseType == SuspenseEntryType.SUSPENSE_VARIANCE_HOLD && s.Amount.AmountMinorUnits == 5_000L);
        Assert.Contains(result.SuspenseEntries, s => s.SuspenseType == SuspenseEntryType.SUSPENSE_UNEXPLAINED_DEBIT && s.Amount.AmountMinorUnits == 1_500L);
    }

    [Fact]
    public void Bai2StatementFile_RejectsUnbalancedOpeningClosingLedger()
    {
        var ex = Assert.Throws<DomainException>(() =>
            Bai2StatementFile.Create(
                Guid.CreateVersion7(),
                "021000021",
                "IPPLATFORMSVC",
                "BADLEDGER",
                new DateOnly(2026, 12, 28),
                new string('b', 64),
                openingLedgerMinorUnits: 50_000_000L,
                closingLedgerMinorUnits: 49_999_999L, // Off by 1 cent!
                totalCreditsMinorUnits: 0L,
                totalDebitsMinorUnits: 0L,
                fileControlTotalMinorUnits: 99_999_999L,
                recordCount: 6,
                "USD",
                NowUtc));

        Assert.Equal("BAI2_CONTROL_TOTAL_MISMATCH", ex.Code);
        Assert.Equal(422, ex.HttpStatusCode);
    }
}
