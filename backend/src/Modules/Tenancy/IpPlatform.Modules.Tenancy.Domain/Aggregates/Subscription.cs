using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using IpPlatform.Modules.Tenancy.Domain.ValueObjects;

namespace IpPlatform.Modules.Tenancy.Domain.Aggregates;

public sealed class Subscription : AggregateRoot<Guid>
{
    public const long StandardPlanMonthlyMinorUnits = 50_000L; // $500.00 / month
    public const string StandardPlanCurrency = "USD";

    public Guid TenantId { get; private set; }
    public PlanTier PlanTier { get; private set; }
    public SubscriptionStatus Status { get; private set; }
    public Money MonthlyFee { get; private set; } = Money.Usd(StandardPlanMonthlyMinorUnits);
    public BillingCycle BillingCycle { get; private set; } = null!;
    public PaymentMethodSummary PaymentMethod { get; private set; } = null!;
    public DateTimeOffset StartedAtUtc { get; private set; }

    private Subscription()
    {
    }

    private Subscription(
        Guid id,
        Guid tenantId,
        PlanTier planTier,
        Money monthlyFee,
        BillingCycle billingCycle,
        PaymentMethodSummary paymentMethod,
        DateTimeOffset startedAtUtc) : base(id)
    {
        TenantId = tenantId;
        PlanTier = planTier;
        Status = SubscriptionStatus.ACTIVE;
        MonthlyFee = monthlyFee;
        BillingCycle = billingCycle;
        PaymentMethod = paymentMethod;
        StartedAtUtc = startedAtUtc;
    }

    public static Subscription ActivateStandardPlan(
        Guid tenantId,
        PaymentMethodSummary paymentMethod,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required to activate a subscription.");
        }

        ArgumentNullException.ThrowIfNull(paymentMethod);

        return new Subscription(
            Guid.CreateVersion7(),
            tenantId,
            PlanTier.STANDARD,
            Money.FromMinorUnits(StandardPlanMonthlyMinorUnits, StandardPlanCurrency),
            BillingCycle.MonthlyFrom(nowUtc),
            paymentMethod,
            nowUtc);
    }
}
