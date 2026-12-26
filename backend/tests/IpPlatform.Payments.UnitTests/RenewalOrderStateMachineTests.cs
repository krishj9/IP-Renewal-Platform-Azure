using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Domain.Enums;
using IpPlatform.Modules.OpsAudit.Domain.ValueObjects;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.Services;
using Xunit;

namespace IpPlatform.Payments.UnitTests;

public sealed class RenewalOrderStateMachineTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset NowUtc = new(2026, 2, 1, 10, 0, 0, TimeSpan.Zero);

    private static RenewalOrder CreateSampleOrder(string jur = "EP", string window = "EP-YR-04")
    {
        var channel = FeeScheduleCalculator.ResolveChannel(jur);
        var quote = FeeScheduleCalculator.CalculateQuote("PATENT", jur, window);
        return RenewalOrder.CreateEstimated(
            TenantId,
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "PATENT",
            jur,
            window,
            new DateOnly(2026, 5, 31),
            new DateOnly(2026, 11, 30),
            channel,
            quote,
            NowUtc);
    }

    [Fact]
    public void GoldenRule1_Approve_RejectedWhenNotInstructedPay()
    {
        var estimated = CreateSampleOrder();
        var ex1 = Assert.Throws<DomainException>(() => estimated.Approve("fin-1", NowUtc));
        Assert.Equal("FINANCE_APPROVAL_PRECONDITION_FAILED", ex1.Code);
        Assert.Equal(409, ex1.HttpStatusCode);

        estimated.Instruct(RenewalInstructionDecision.LAPSE, "ip-1", NowUtc);
        var ex2 = Assert.Throws<DomainException>(() => estimated.Approve("fin-1", NowUtc));
        Assert.Equal("FINANCE_APPROVAL_PRECONDITION_FAILED", ex2.Code);
    }

    [Fact]
    public void GoldenRule1_Dispatch_RejectedWithoutFinanceApproval()
    {
        var order = CreateSampleOrder();
        order.Instruct(RenewalInstructionDecision.PAY, "ip-1", NowUtc);

        var ex = Assert.Throws<DomainException>(() => order.MarkDispatched(NowUtc));
        Assert.Equal("DISPATCH_REQUIRES_APPROVAL", ex.Code);
        Assert.Equal(409, ex.HttpStatusCode);
    }

    [Fact]
    public void GoldenRule2_ConfirmPaid_RequiresDispatchedStateAndReceiptMetadata()
    {
        var order = CreateSampleOrder();
        order.Instruct(RenewalInstructionDecision.PAY, "ip-1", NowUtc);
        order.Approve("fin-1", NowUtc);

        // Cannot confirm directly from APPROVED
        var exState = Assert.Throws<DomainException>(() => order.ConfirmPaid(
            Guid.CreateVersion7(), "REF-1", Money.Usd(120_000), Money.Zero("USD"), NowUtc));
        Assert.Equal("INVALID_CONFIRMATION_STATE", exState.Code);

        order.MarkDispatched(NowUtc);

        // Cannot confirm without receipt document ID
        var exDoc = Assert.Throws<DomainException>(() => order.ConfirmPaid(
            Guid.Empty, "REF-1", Money.Usd(120_000), Money.Zero("USD"), NowUtc));
        Assert.Equal("MISSING_RECEIPT_DOCUMENT", exDoc.Code);
    }

    [Fact]
    public void GoldenRule3_ControlledRetry_MintsIncrementedIdempotencyKey()
    {
        var order = CreateSampleOrder();
        order.Instruct(RenewalInstructionDecision.PAY, "ip-1", NowUtc);
        order.Approve("fin-1", NowUtc);

        var key1 = order.MarkDispatched(NowUtc);
        Assert.Equal($"{order.Id:N}:1", key1.Value);

        order.MarkException("HTTP_500", null, null, NowUtc);
        order.PrepareControlledRetry("ops-1", NowUtc);

        var key2 = order.MarkDispatched(NowUtc);
        Assert.Equal($"{order.Id:N}:2", key2.Value);
        Assert.NotEqual(key1.Value, key2.Value);
    }

    [Fact]
    public void GoldenRule5_RenewalInvoice_SeparatesPassThroughFromPlatformServiceFee()
    {
        var order = CreateSampleOrder(jur: "JP", window: "JP-ANN-01");
        order.Instruct(RenewalInstructionDecision.PAY, "ip-1", NowUtc);
        order.Approve("fin-1", NowUtc);
        order.MarkDispatched(NowUtc);
        order.ConfirmPaid(
            Guid.CreateVersion7(),
            "AGENT-JP-001",
            Money.Usd(107_000), // Actual PTO fee (+FX variance)
            Money.Usd(15_000),  // Local Agent pass-through
            NowUtc);

        var invoice = RenewalInvoice.IssueForConfirmedOrder(order, NowUtc);

        Assert.Equal("RENEWAL", invoice.InvoiceType);
        Assert.Equal(3, invoice.LineItems.Count);
        Assert.Contains(invoice.LineItems, li => li.Category == RenewalInvoiceLineCategory.PASS_THROUGH_PTO_FEE && li.LineTotal.AmountMinorUnits == 107_000);
        Assert.Contains(invoice.LineItems, li => li.Category == RenewalInvoiceLineCategory.PASS_THROUGH_AGENT_FEE && li.LineTotal.AmountMinorUnits == 15_000);
        Assert.Contains(invoice.LineItems, li => li.Category == RenewalInvoiceLineCategory.PLATFORM_SERVICE_FEE && li.LineTotal.AmountMinorUnits == 15_000);
        Assert.Equal(137_000L, invoice.TotalAmount.AmountMinorUnits);
    }

    [Theory]
    [InlineData(5, SlaPriority.CRITICAL)]
    [InlineData(7, SlaPriority.CRITICAL)]
    [InlineData(20, SlaPriority.HIGH)]
    [InlineData(45, SlaPriority.MEDIUM)]
    [InlineData(90, SlaPriority.LOW)]
    public void SlaPriorityCalculator_MapsDaysRemainingCorrectly(int daysRemaining, SlaPriority expected)
    {
        var asOf = new DateOnly(2026, 1, 1);
        var due = asOf.AddDays(daysRemaining);
        Assert.Equal(expected, SlaPriorityCalculator.Calculate(due, asOf));
    }
}
