using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Events;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;

namespace IpPlatform.Modules.Docketing.Domain.Aggregates;

public sealed class IpAsset : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public AssetType AssetType { get; private set; }
    public JurisdictionCode Jurisdiction { get; private set; } = null!;
    public string Title { get; private set; } = string.Empty;
    public string OfficialNumber { get; private set; } = string.Empty;
    public DateOnly? FilingDate { get; private set; }
    public DateOnly GrantDate { get; private set; }
    public AssetStatus Status { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private IpAsset()
    {
    }

    private IpAsset(
        Guid id,
        Guid tenantId,
        AssetType assetType,
        JurisdictionCode jurisdiction,
        string title,
        string officialNumber,
        DateOnly? filingDate,
        DateOnly grantDate,
        DateTimeOffset nowUtc) : base(id)
    {
        TenantId = tenantId;
        AssetType = assetType;
        Jurisdiction = jurisdiction;
        Title = title;
        OfficialNumber = officialNumber;
        FilingDate = filingDate;
        GrantDate = grantDate;
        Status = AssetStatus.ACTIVE;
        CreatedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
    }

    public static IpAsset Create(
        Guid tenantId,
        AssetType assetType,
        JurisdictionCode jurisdiction,
        string title,
        string officialNumber,
        DateOnly grantDate,
        DateOnly? filingDate,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.", httpStatusCode: 400);
        }

        ArgumentNullException.ThrowIfNull(jurisdiction);

        if (string.IsNullOrWhiteSpace(title))
        {
            throw new DomainException("INVALID_ASSET_TITLE", "Asset title is required.", httpStatusCode: 400);
        }

        var normalizedTitle = title.Trim();
        if (normalizedTitle.Length > 250)
        {
            throw new DomainException("INVALID_ASSET_TITLE", "Asset title cannot exceed 250 characters.", httpStatusCode: 400);
        }

        if (string.IsNullOrWhiteSpace(officialNumber))
        {
            throw new DomainException("INVALID_OFFICIAL_NUMBER", "Official patent/registration number is required.", httpStatusCode: 400);
        }

        var normalizedNumber = officialNumber.Trim().ToUpperInvariant();
        if (normalizedNumber.Length > 64)
        {
            throw new DomainException("INVALID_OFFICIAL_NUMBER", "Official number cannot exceed 64 characters.", httpStatusCode: 400);
        }

        if (filingDate.HasValue && filingDate.Value > grantDate)
        {
            throw new DomainException("INVALID_FILING_DATE", "Filing date cannot be later than grant date.", httpStatusCode: 400);
        }

        var asset = new IpAsset(
            Guid.CreateVersion7(),
            tenantId,
            assetType,
            jurisdiction,
            normalizedTitle,
            normalizedNumber,
            filingDate,
            grantDate,
            nowUtc);

        asset.RaiseDomainEvent(new IpAssetCreatedDomainEvent(
            Guid.CreateVersion7(),
            nowUtc,
            asset.TenantId,
            asset.Id,
            asset.AssetType,
            asset.Jurisdiction.Value,
            asset.OfficialNumber));

        return asset;
    }
}
