using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Domain.Enums;

namespace IpPlatform.Modules.Docketing.Domain.Events;

public sealed record IpAssetCreatedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid AssetId,
    AssetType AssetType,
    string JurisdictionCode,
    string OfficialNumber) : IDomainEvent;

public sealed record DocketEventGeneratedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid DocketEventId,
    Guid AssetId,
    string WindowLabel,
    DateOnly DueDate,
    string RuleVersion) : IDomainEvent;

public sealed record DocketEventVerifiedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid DocketEventId,
    Guid AssetId,
    string WindowLabel,
    DateOnly DueDate,
    string VerifiedByActorId) : IDomainEvent;

public sealed record DocumentAttachedDomainEvent(
    Guid EventId,
    DateTimeOffset OccurredAtUtc,
    Guid TenantId,
    Guid DocumentId,
    DocumentOwnerType OwnerType,
    Guid OwnerId,
    string Sha256Hash) : IDomainEvent;
