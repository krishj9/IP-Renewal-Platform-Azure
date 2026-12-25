namespace IpPlatform.Modules.Tenancy.Domain.Enums;

public enum PlanTier
{
    STANDARD = 1
}

public enum TenantStatus
{
    ACTIVE = 1
}

public enum SubscriptionStatus
{
    ACTIVE = 1
}

public enum InvoiceType
{
    SOFTWARE = 1,
    RENEWAL = 2
}

public enum InvoiceStatus
{
    ISSUED = 1,
    PAID = 2,
    VOID = 3
}

public enum InvoiceLineCategory
{
    SUBSCRIPTION = 1,
    PLATFORM_SERVICE_FEE = 2,
    PASS_THROUGH_PTO_FEE = 3,
    PASS_THROUGH_AGENT_FEE = 4
}
