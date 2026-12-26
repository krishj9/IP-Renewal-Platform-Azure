namespace IpPlatform.BuildingBlocks.Domain;

public static class Roles
{
    public const string System = "SYSTEM";
    public const string CompanyAdmin = "COMPANY_ADMIN";
    public const string IpManager = "IP_MANAGER";
    public const string FinanceApprover = "FINANCE_APPROVER";
    public const string PlatformOps = "PLATFORM_OPS";
    public const string OpsAdmin = "OPS_ADMIN";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        System,
        CompanyAdmin,
        IpManager,
        FinanceApprover,
        PlatformOps,
        OpsAdmin
    };

    public static string Normalize(string role)
    {
        var upper = role.Trim().ToUpperInvariant();
        return string.Equals(upper, OpsAdmin, StringComparison.Ordinal) ? PlatformOps : upper;
    }
}
