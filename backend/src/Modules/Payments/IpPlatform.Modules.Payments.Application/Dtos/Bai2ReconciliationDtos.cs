using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;

namespace IpPlatform.Modules.Payments.Application.Dtos;

public sealed record Bai2StatementSummaryDto(
    Guid Id,
    string SenderId,
    string ReceiverId,
    string FileId,
    DateOnly AsOfDate,
    string FileSha256,
    long OpeningLedgerMinorUnits,
    long ClosingLedgerMinorUnits,
    long TotalCreditsMinorUnits,
    long TotalDebitsMinorUnits,
    long FileControlTotalMinorUnits,
    int RecordCount,
    int LineCount,
    string Currency,
    DateTimeOffset IngestedAtUtc);

public sealed record VarianceJournalLineDto(
    Guid Id,
    string Category,
    long VarianceMinorUnits,
    string Currency,
    string Explanation,
    DateTimeOffset RecordedAtUtc);

public sealed record CashReconciliationMatchDto(
    Guid Id,
    Guid? RenewalOrderId,
    Guid? PaymentInstructionId,
    Guid Bai2LineId,
    Guid? ReceiptDocumentId,
    string MatchMode,
    long ObligationMinorUnits,
    long BankSettledMinorUnits,
    long VarianceMinorUnits,
    string Currency,
    DateTimeOffset ReconciledAtUtc,
    IReadOnlyList<VarianceJournalLineDto> VarianceLines);

public sealed record SuspenseLedgerEntryDto(
    Guid Id,
    Guid TenantId,
    Guid Bai2LineId,
    Guid? ExceptionTicketId,
    string SuspenseType,
    long AmountMinorUnits,
    string Currency,
    string Status,
    string Reason,
    string? ResolutionNotes,
    string? ResolvedByActorId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ResolvedAtUtc);

public sealed record CashReconciliationSummaryDto(
    int StatementsIngested,
    int TotalMatches,
    int ExactMatches,
    int ToleranceVarianceMatches,
    int OpenSuspenseCount,
    long OpenSuspenseTotalMinorUnits,
    string Currency,
    IReadOnlyList<Bai2StatementSummaryDto> Statements,
    IReadOnlyList<CashReconciliationMatchDto> RecentMatches);

public sealed record Bai2IngestResultDto(
    int FilesProcessed,
    int DuplicateFilesSkipped,
    int MatchesCreated,
    int OrdersUpgradedToCashReconciled,
    int VarianceJournalEntriesBooked,
    int SuspenseEntriesOpened,
    IReadOnlyList<CashReconciliationMatchDto> Matches,
    IReadOnlyList<SuspenseLedgerEntryDto> SuspenseEntries);

public static class Bai2ReconciliationMappings
{
    public static Bai2StatementSummaryDto ToDto(this Bai2StatementFile file) => new(
        file.Id,
        file.SenderId,
        file.ReceiverId,
        file.FileId,
        file.AsOfDate,
        file.FileSha256,
        file.OpeningLedgerMinorUnits,
        file.ClosingLedgerMinorUnits,
        file.TotalCreditsMinorUnits,
        file.TotalDebitsMinorUnits,
        file.FileControlTotalMinorUnits,
        file.RecordCount,
        file.Lines.Count,
        file.Currency,
        file.IngestedAtUtc);

    public static CashReconciliationMatchDto ToDto(this CashReconciliationMatch m) => new(
        m.Id,
        m.RenewalOrderId,
        m.PaymentInstructionId,
        m.Bai2LineId,
        m.ReceiptDocumentId,
        m.MatchMode.ToString(),
        m.ObligationMinorUnits,
        m.BankSettledMinorUnits,
        m.VarianceMinorUnits,
        m.Currency,
        m.ReconciledAtUtc,
        m.VarianceLines.Select(v => new VarianceJournalLineDto(
            v.Id,
            v.Category,
            v.VarianceMinorUnits,
            v.Currency,
            v.Explanation,
            v.RecordedAtUtc)).ToList());

    public static SuspenseLedgerEntryDto ToDto(this SuspenseLedgerEntry s) => new(
        s.Id,
        s.TenantId,
        s.Bai2LineId,
        s.ExceptionTicketId,
        s.SuspenseType.ToString(),
        s.Amount.AmountMinorUnits,
        s.Amount.Currency,
        s.Status.ToString(),
        s.Reason,
        s.ResolutionNotes,
        s.ResolvedByActorId,
        s.CreatedAtUtc,
        s.ResolvedAtUtc);
}
