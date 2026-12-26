using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Events;

public sealed record RenewalOrderCreatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid DocketEventId,
    PtoChannel Channel,
    long QuotedTotalMinorUnits) : IDomainEvent;

public sealed record RenewalApprovedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid RenewalOrderId,
    string ApprovedByActorId) : IDomainEvent;

public sealed record RenewalConfirmedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid DocketEventId,
    Guid AssetId,
    Guid ReceiptDocumentId) : IDomainEvent;
