namespace IpPlatform.Modules.Docketing.Domain.Enums;

public enum AssetType
{
    PATENT,
    TRADEMARK
}

public enum AssetStatus
{
    ACTIVE,
    LAPSED,
    EXPIRED
}

public enum DocketEventType
{
    MAINTENANCE_FEE,
    ANNUAL_RENEWAL,
    TRADEMARK_RENEWAL
}

public enum VerificationStatus
{
    UNVERIFIED,
    VERIFIED
}

public enum DocumentOwnerType
{
    ASSET,
    PTO_TRANSACTION
}
