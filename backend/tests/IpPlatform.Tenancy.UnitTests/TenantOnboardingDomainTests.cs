using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Application.Commands.OnboardTenant;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using IpPlatform.Modules.Tenancy.Domain.Events;
using IpPlatform.Modules.Tenancy.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Tenancy.UnitTests;

public sealed class TenantOnboardingDomainTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void OnboardStandardPlanAndInvoice_ProducesExpectedAggregatesAndEvents()
    {
        var tenant = Tenant.Onboard("Acme Robotics Inc.", "Jane Doe", "billing@acme.example", "us", Now);
        Assert.Equal("US", tenant.CountryCode);
        Assert.Equal("billing@acme.example", tenant.BillingEmail);
        Assert.Equal(TenantStatus.ACTIVE, tenant.Status);
        Assert.Contains(tenant.DomainEvents, e => e is TenantOnboardedDomainEvent);

        var paymentMethod = PaymentMethodSummary.Create("visa", "4242", "tok_mock_12345");
        var subscription = Subscription.ActivateStandardPlan(tenant.Id, paymentMethod, Now);

        Assert.Equal(PlanTier.STANDARD, subscription.PlanTier);
        Assert.Equal(SubscriptionStatus.ACTIVE, subscription.Status);
        Assert.Equal(50_000L, subscription.MonthlyFee.AmountMinorUnits);
        Assert.Equal("USD", subscription.MonthlyFee.Currency);
        Assert.Equal(new DateOnly(2026, 12, 25), subscription.BillingCycle.PeriodStart);
        Assert.Equal(new DateOnly(2027, 1, 25), subscription.BillingCycle.PeriodEnd);

        var invoice = SoftwareInvoice.IssueForSubscription(subscription, Now);

        Assert.Equal(InvoiceType.SOFTWARE, invoice.InvoiceType);
        Assert.Equal(InvoiceStatus.ISSUED, invoice.Status);
        Assert.Equal(50_000L, invoice.TotalAmount.AmountMinorUnits);
        Assert.Equal("USD", invoice.TotalAmount.Currency);
        Assert.Single(invoice.LineItems);
        Assert.Equal(InvoiceLineCategory.SUBSCRIPTION, invoice.LineItems.Single().Category);
        Assert.Contains(invoice.DomainEvents, e => e is SoftwareInvoiceIssuedDomainEvent);
    }

    [Theory]
    [InlineData(InvoiceLineCategory.PASS_THROUGH_PTO_FEE)]
    [InlineData(InvoiceLineCategory.PASS_THROUGH_AGENT_FEE)]
    [InlineData(InvoiceLineCategory.PLATFORM_SERVICE_FEE)]
    public void SoftwareInvoice_RejectsNonSubscriptionLineItemCategory(InvoiceLineCategory badCategory)
    {
        var tenant = Tenant.Onboard("Acme Robotics Inc.", "Jane Doe", "billing@acme.example", "US", Now);
        var paymentMethod = PaymentMethodSummary.Create("VISA", "4242", "tok_mock_12345");
        var subscription = Subscription.ActivateStandardPlan(tenant.Id, paymentMethod, Now);

        var ex = Assert.Throws<DomainException>(() => SoftwareInvoice.IssueForSubscription(
            subscription,
            Now,
            [(badCategory, "Invalid line", 1, Money.Usd(15_000))]));

        Assert.Equal("INVALID_SOFTWARE_INVOICE_CATEGORY", ex.Code);
    }

    [Fact]
    public void OnboardTenantValidator_ValidatesRequiredFields()
    {
        var validator = new OnboardTenantCommandValidator();

        var invalid = new OnboardTenantCommand("", "", "not-an-email", "USA", "", "12ab", "");
        var result = validator.Validate(invalid);

        Assert.False(result.IsValid);
        Assert.True(result.Errors.Count >= 6);

        var valid = new OnboardTenantCommand("Acme Robotics Inc.", "Jane Doe", "billing@acme.example", "US", "VISA", "4242", "tok_mock_01");
        Assert.True(validator.Validate(valid).IsValid);
    }
}
