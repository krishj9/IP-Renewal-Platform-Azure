using IpPlatform.BuildingBlocks.Application.Abstractions;

namespace IpPlatform.BuildingBlocks.Application.IntegrationEvents;

public sealed record DocketEventVerifiedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid DocketEventId,
    Guid AssetId,
    string AssetType,
    string JurisdictionCode,
    string WindowLabel,
    DateOnly DueDate,
    DateOnly GraceEndDate,
    string RuleVersion,
    string VerifiedByActorId,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record RenewalApprovedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid RenewalOrderId,
    string Channel,
    int AttemptNumber,
    string ApprovedByActorId,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record CheckPtoStatusIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid PtoTransactionId,
    string Channel,
    string IdempotencyKey,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record RenewalConfirmedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid DocketEventId,
    Guid AssetId,
    string WindowLabel,
    DateOnly CompletedDueDate,
    Guid ReceiptDocumentId,
    Guid RenewalInvoiceId,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record PaymentExceptionRaisedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid? PtoTransactionId,
    string Channel,
    string Category,
    DateOnly DueDate,
    string Summary,
    string Detail,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record CheckPaymentRailStatusIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid PaymentInstructionId,
    string Rail,
    string IdempotencyKey,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;

public sealed record InvoiceFundedIntegrationEvent(
    Guid EventId,
    Guid TenantId,
    Guid InvoiceId,
    string InvoiceKind,
    Guid PaymentInstructionId,
    long PaidAmountMinorUnits,
    string Currency,
    DateTimeOffset OccurredAtUtc) : IIntegrationEvent;
