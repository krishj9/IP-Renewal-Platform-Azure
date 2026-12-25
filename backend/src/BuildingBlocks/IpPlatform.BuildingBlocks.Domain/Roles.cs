namespace IpPlatform.BuildingBlocks.Domain;

public static class Roles
{
    public const string System = "SYSTEM";
    public const string CompanyAdmin = "COMPANY_ADMIN";
    public const string IpManager = "IP_MANAGER";
    public const string FinanceApprover = "FINANCE_APPROVER";
    public const string PlatformOps = "PLATFORM_OPS";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        System,
        CompanyAdmin,
        IpManager,
        FinanceApprover,
        PlatformOps
    };
}
