using IpPlatform.BuildingBlocks.Application.Abstractions;

namespace IpPlatform.Modules.Payments.Application.Dtos;

public sealed record PtoTransactionDto(
    Guid Id,
    Guid RenewalOrderId,
    string Channel,
    string IdempotencyKey,
    int AttemptNumber,
    string? BatchId,
    string Status,
    string? ExternalReference,
    Guid? ReceiptDocumentId,
    long? ActualPtoFeeMinorUnits,
    long? ActualAgentFeeMinorUnits,
    string Currency,
    string? FailureCode,
    string? FailureDetail,
    DateTimeOffset SubmittedAtUtc,
    DateTimeOffset? ReconciledAtUtc);

public sealed record RenewalOrderDto(
    Guid Id,
    Guid TenantId,
    Guid DocketEventId,
    Guid AssetId,
    string AssetType,
    string JurisdictionCode,
    string WindowLabel,
    DateOnly DueDate,
    DateOnly GraceEndDate,
    string Channel,
    long QuotedPtoFeeMinorUnits,
    long QuotedAgentFeeMinorUnits,
    long QuotedServiceFeeMinorUnits,
    long QuotedTotalMinorUnits,
    string Currency,
    long? ActualPtoFeeMinorUnits,
    long? ActualAgentFeeMinorUnits,
    string Status,
    string CashReconciliationStatus,
    int AttemptCount,
    string? InstructedByActorId,
    DateTimeOffset? InstructedAtUtc,
    string? ApprovedByActorId,
    DateTimeOffset? ApprovedAtUtc,
    Guid? ConfirmedReceiptDocumentId,
    string? ExternalReceiptReference,
    DateTimeOffset? ConfirmedAtUtc,
    string? LastExceptionReason,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<PtoTransactionDto> Transactions);

public sealed record RenewalInvoiceLineItemDto(
    Guid LineItemId,
    string Category,
    string Description,
    int Quantity,
    long UnitAmountMinorUnits,
    long LineTotalMinorUnits,
    string Currency);

public sealed record RenewalInvoiceDto(
    Guid InvoiceId,
    Guid TenantId,
    Guid RenewalOrderId,
    string InvoiceNumber,
    string InvoiceType,
    string Status,
    long TotalAmountMinorUnits,
    string Currency,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset DueAtUtc,
    IReadOnlyList<RenewalInvoiceLineItemDto> LineItems);

public sealed record BulkDispatchResultDto(
    string? BatchId,
    int TotalProcessed,
    int ConfirmedCount,
    int ExceptionCount,
    IReadOnlyList<RenewalOrderDto> Orders);

public sealed record ResolveExceptionResultDto(
    ExceptionTicketSummary Ticket,
    RenewalOrderDto RenewalOrder);

public sealed record MockPtoModeDto(
    string Channel,
    string Mode);
