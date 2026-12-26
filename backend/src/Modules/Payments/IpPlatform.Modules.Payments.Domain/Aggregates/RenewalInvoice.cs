using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

/// <summary>
/// Golden Rule #5 (Honest Accounting): Explicitly separates PASS_THROUGH_PTO_FEE and
/// PASS_THROUGH_AGENT_FEE from PLATFORM_SERVICE_FEE on RENEWAL invoices.
/// </summary>
public sealed class RenewalInvoice : AggregateRoot<Guid>
{
    private readonly List<RenewalInvoiceLineItem> _lineItems = [];

    public Guid TenantId { get; private set; }
    public Guid RenewalOrderId { get; private set; }
    public string InvoiceNumber { get; private set; } = string.Empty;
    public string InvoiceType { get; private set; } = "RENEWAL";
    public RenewalInvoiceStatus Status { get; private set; }
    public Money TotalAmount { get; private set; } = Money.Zero("USD");
    public DateTimeOffset IssuedAtUtc { get; private set; }
    public DateTimeOffset DueAtUtc { get; private set; }
    public IReadOnlyCollection<RenewalInvoiceLineItem> LineItems => _lineItems.AsReadOnly();

    private RenewalInvoice()
    {
    }

    private RenewalInvoice(
        Guid id,
        Guid tenantId,
        Guid renewalOrderId,
        string invoiceNumber,
        Money totalAmount,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset dueAtUtc,
        IEnumerable<RenewalInvoiceLineItem> lineItems) : base(id)
    {
        TenantId = tenantId;
        RenewalOrderId = renewalOrderId;
        InvoiceNumber = invoiceNumber;
        InvoiceType = "RENEWAL";
        Status = RenewalInvoiceStatus.ISSUED;
        TotalAmount = totalAmount;
        IssuedAtUtc = issuedAtUtc;
        DueAtUtc = dueAtUtc;
        _lineItems.AddRange(lineItems);
    }

    public static RenewalInvoice IssueForConfirmedOrder(
        RenewalOrder order,
        DateTimeOffset issuedAtUtc)
    {
        ArgumentNullException.ThrowIfNull(order);

        if (order.Status != RenewalOrderStatus.CONFIRMED_PAID)
        {
            throw new DomainException(
                "INVOICE_REQUIRES_CONFIRMED_PAYMENT",
                "Renewal invoices can only be issued after payment is CONFIRMED_PAID.",
                httpStatusCode: 409);
        }

        var invoiceId = Guid.CreateVersion7();
        var items = new List<RenewalInvoiceLineItem>();

        var actualPto = order.ActualPtoFeeOrQuoted;
        items.Add(RenewalInvoiceLineItem.Create(
            order.TenantId,
            invoiceId,
            RenewalInvoiceLineCategory.PASS_THROUGH_PTO_FEE,
            $"Official {order.JurisdictionCode} PTO Renewal Fee ({order.WindowLabel})",
            1,
            actualPto));

        var actualAgent = order.ActualAgentFeeOrQuoted;
        if (actualAgent.AmountMinorUnits > 0)
        {
            items.Add(RenewalInvoiceLineItem.Create(
                order.TenantId,
                invoiceId,
                RenewalInvoiceLineCategory.PASS_THROUGH_AGENT_FEE,
                $"Local Foreign Agent Fee ({order.JurisdictionCode})",
                1,
                actualAgent));
        }

        items.Add(RenewalInvoiceLineItem.Create(
            order.TenantId,
            invoiceId,
            RenewalInvoiceLineCategory.PLATFORM_SERVICE_FEE,
            $"IP Renewal Platform Service Fee ({order.WindowLabel})",
            1,
            order.QuotedServiceFee));

        var total = items.Aggregate(
            Money.Zero(actualPto.Currency),
            (acc, item) => acc + item.LineTotal);

        // Use the random trailing 12 hex characters of UUIDv7 (not the leading timestamp prefix)
        // so multiple invoices issued within the same millisecond never collide.
        var shortSuffix = invoiceId.ToString("N")[^12..].ToUpperInvariant();
        var invoiceNumber = $"INV-RNW-{issuedAtUtc:yyyyMM}-{shortSuffix}";

        return new RenewalInvoice(
            invoiceId,
            order.TenantId,
            order.Id,
            invoiceNumber,
            total,
            issuedAtUtc,
            issuedAtUtc.AddDays(30),
            items);
    }

    public void MarkPaid(DateTimeOffset paidAtUtc)
    {
        if (Status == RenewalInvoiceStatus.PAID)
        {
            return;
        }

        if (Status == RenewalInvoiceStatus.VOID)
        {
            throw new DomainException(
                "INVOICE_VOID_CANNOT_BE_PAID",
                $"Void renewal invoice '{InvoiceNumber}' cannot be marked PAID.",
                httpStatusCode: 409);
        }

        Status = RenewalInvoiceStatus.PAID;
    }
}
