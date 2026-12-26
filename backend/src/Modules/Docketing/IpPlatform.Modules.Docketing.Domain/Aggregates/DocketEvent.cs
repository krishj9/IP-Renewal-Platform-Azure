using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Events;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;

namespace IpPlatform.Modules.Docketing.Domain.Aggregates;

public sealed class DocketEvent : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid AssetId { get; private set; }
    public DocketEventType EventType { get; private set; }
    public string WindowLabel { get; private set; } = string.Empty;
    public DeadlineWindow Window { get; private set; } = null!;
    public RuleVersion RuleVersion { get; private set; } = null!;
    public VerificationStatus VerificationStatus { get; private set; }
    public string? VerifiedByActorId { get; private set; }
    public DateTimeOffset? VerifiedAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }

    private DocketEvent()
    {
    }

    private DocketEvent(
        Guid id,
        Guid tenantId,
        Guid assetId,
        DocketEventType eventType,
        string windowLabel,
        DeadlineWindow window,
        RuleVersion ruleVersion,
        DateTimeOffset createdAtUtc) : base(id)
    {
        TenantId = tenantId;
        AssetId = assetId;
        EventType = eventType;
        WindowLabel = windowLabel;
        Window = window;
        RuleVersion = ruleVersion;
        VerificationStatus = VerificationStatus.UNVERIFIED;
        CreatedAtUtc = createdAtUtc;
    }

    public static DocketEvent CreateUnverified(
        Guid tenantId,
        Guid assetId,
        DocketEventType eventType,
        string windowLabel,
        DeadlineWindow window,
        RuleVersion ruleVersion,
        DateTimeOffset createdAtUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.", httpStatusCode: 400);
        }

        if (assetId == Guid.Empty)
        {
            throw new DomainException("INVALID_ASSET_ID", "Asset ID is required.", httpStatusCode: 400);
        }

        if (string.IsNullOrWhiteSpace(windowLabel))
        {
            throw new DomainException("INVALID_WINDOW_LABEL", "Window label is required.", httpStatusCode: 400);
        }

        var normalizedLabel = windowLabel.Trim().ToUpperInvariant();
        if (normalizedLabel.Length > 40)
        {
            throw new DomainException("INVALID_WINDOW_LABEL", "Window label cannot exceed 40 characters.", httpStatusCode: 400);
        }

        ArgumentNullException.ThrowIfNull(window);
        ArgumentNullException.ThrowIfNull(ruleVersion);

        var docketEvent = new DocketEvent(
            Guid.CreateVersion7(),
            tenantId,
            assetId,
            eventType,
            normalizedLabel,
            window,
            ruleVersion,
            createdAtUtc);

        docketEvent.RaiseDomainEvent(new DocketEventGeneratedDomainEvent(
            Guid.CreateVersion7(),
            createdAtUtc,
            docketEvent.TenantId,
            docketEvent.Id,
            docketEvent.AssetId,
            docketEvent.WindowLabel,
            docketEvent.Window.DueDate,
            docketEvent.RuleVersion.Value));

        return docketEvent;
    }

    public void Verify(string actorId, DateTimeOffset verifiedAtUtc)
    {
        if (VerificationStatus == VerificationStatus.VERIFIED)
        {
            throw new DomainException(
                "ALREADY_VERIFIED",
                $"Docket event '{WindowLabel}' has already been verified.",
                httpStatusCode: 409);
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Verifier actor ID is required.", httpStatusCode: 400);
        }

        VerificationStatus = VerificationStatus.VERIFIED;
        VerifiedByActorId = actorId.Trim();
        VerifiedAtUtc = verifiedAtUtc;

        RaiseDomainEvent(new DocketEventVerifiedDomainEvent(
            Guid.CreateVersion7(),
            verifiedAtUtc,
            TenantId,
            Id,
            AssetId,
            WindowLabel,
            Window.DueDate,
            VerifiedByActorId));
    }
}
