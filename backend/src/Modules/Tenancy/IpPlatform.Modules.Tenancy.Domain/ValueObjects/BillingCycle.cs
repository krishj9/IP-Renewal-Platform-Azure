using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Tenancy.Domain.ValueObjects;

public sealed record BillingCycle
{
    public DateOnly PeriodStart { get; }
    public DateOnly PeriodEnd { get; }

    private BillingCycle(DateOnly periodStart, DateOnly periodEnd)
    {
        PeriodStart = periodStart;
        PeriodEnd = periodEnd;
    }

    public static BillingCycle Create(DateOnly periodStart, DateOnly periodEnd)
    {
        if (periodEnd <= periodStart)
        {
            throw new DomainException(
                "INVALID_BILLING_CYCLE",
                "Billing cycle end date must be after start date.");
        }

        return new BillingCycle(periodStart, periodEnd);
    }

    public static BillingCycle MonthlyFrom(DateTimeOffset startUtc)
    {
        var start = DateOnly.FromDateTime(startUtc.UtcDateTime);
        return Create(start, start.AddMonths(1));
    }
}
