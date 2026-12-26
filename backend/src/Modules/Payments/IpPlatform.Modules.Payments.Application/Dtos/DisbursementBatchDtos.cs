using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;

namespace IpPlatform.Modules.Payments.Application.Dtos;

public sealed record DisbursementBatchItemDto(
    Guid Id,
    Guid RenewalOrderId,
    string IdempotencyKey,
    string TraceNumber,
    int SequenceNumber,
    long AmountMinorUnits,
    string Currency,
    string Status,
    string? ReturnCode,
    string? Detail);

public sealed record DisbursementBatchDto(
    Guid Id,
    Guid TenantId,
    string BatchNumber,
    string Rail,
    string? SecCode,
    DateOnly FileDate,
    string FileIdModifier,
    string EncryptedFileName,
    string PlaintextSha256,
    string CiphertextSha256,
    string? RecipientPgpFingerprint,
    int RecordCount,
    string? EntryHash,
    long TotalDebitMinorUnits,
    long TotalCreditMinorUnits,
    string Currency,
    string Status,
    string? AckDetail,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UploadedAtUtc,
    DateTimeOffset? AckedAtUtc,
    IReadOnlyList<DisbursementBatchItemDto> Items);

public sealed record BankInboundIngestionResultDto(
    int FilesProcessed,
    int ItemsUpdated,
    int ExceptionsOpened,
    IReadOnlyList<string> SummaryNotes);

public static class DisbursementBatchMappings
{
    public static DisbursementBatchItemDto ToDto(this DisbursementBatchItem item) => new(
        item.Id,
        item.RenewalOrderId,
        item.IdempotencyKey,
        item.TraceNumber,
        item.SequenceNumber,
        item.Amount.AmountMinorUnits,
        item.Amount.Currency,
        item.Status.ToString(),
        item.ReturnCode,
        item.Detail);

    public static DisbursementBatchDto ToDto(this DisbursementBatch batch) => new(
        batch.Id,
        batch.TenantId,
        batch.BatchNumber,
        batch.Rail.ToString(),
        batch.SecCode,
        batch.FileDate,
        batch.FileIdModifier.ToString(),
        batch.EncryptedFileName,
        batch.PlaintextSha256,
        batch.CiphertextSha256,
        batch.RecipientPgpFingerprint,
        batch.RecordCount,
        batch.EntryHash,
        batch.TotalDebitMinorUnits,
        batch.TotalCreditMinorUnits,
        batch.Currency,
        batch.Status.ToString(),
        batch.AckDetail,
        batch.CreatedAtUtc,
        batch.UploadedAtUtc,
        batch.AckedAtUtc,
        batch.Items.OrderBy(i => i.SequenceNumber).Select(i => i.ToDto()).ToList());
}
