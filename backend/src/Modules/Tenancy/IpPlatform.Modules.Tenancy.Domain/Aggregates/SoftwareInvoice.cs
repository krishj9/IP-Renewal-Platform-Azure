using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Domain.Entities;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using IpPlatform.Modules.Tenancy.Domain.Events;

namespace IpPlatform.Modules.Tenancy.Domain.Aggregates;

public sealed class SoftwareInvoice : AggregateRoot<Guid>
{
    private readonly List<InvoiceLineItem> _lineItems = [];

    public Guid TenantId { get; private set; }
    public Guid SubscriptionId { get; private set; }
    public string InvoiceNumber { get; private set; } = string.Empty;
    public InvoiceType InvoiceType { get; private set; }
    public InvoiceStatus Status { get; private set; }
    public Money TotalAmount { get; private set; } = Money.Usd(0);
    public DateTimeOffset IssuedAtUtc { get; private set; }
    public DateTimeOffset DueAtUtc { get; private set; }
    public IReadOnlyCollection<InvoiceLineItem> LineItems => _lineItems.AsReadOnly();

    private SoftwareInvoice()
    {
    }

    private SoftwareInvoice(
        Guid id,
        Guid tenantId,
        Guid subscriptionId,
        string invoiceNumber,
        InvoiceType invoiceType,
        Money totalAmount,
        DateTimeOffset issuedAtUtc,
        DateTimeOffset dueAtUtc) : base(id)
    {
        TenantId = tenantId;
        SubscriptionId = subscriptionId;
        InvoiceNumber = invoiceNumber;
        InvoiceType = invoiceType;
        Status = InvoiceStatus.ISSUED;
        TotalAmount = totalAmount;
        IssuedAtUtc = issuedAtUtc;
        DueAtUtc = dueAtUtc;
    }

    public static SoftwareInvoice IssueForSubscription(
        Subscription subscription,
        DateTimeOffset issuedAtUtc,
        IReadOnlyCollection<(InvoiceLineCategory Category, string Description, int Quantity, Money UnitAmount)>? customLines = null)
    {
        ArgumentNullException.ThrowIfNull(subscription);

        var invoiceId = Guid.CreateVersion7();
        // Use the random tail of the UUIDv7 (not the timestamp prefix!) to guarantee uniqueness within the same millisecond.
        var suffix = invoiceId.ToString("N")[^12..].ToUpperInvariant();
        var invoiceNumber = $"INV-SW-{issuedAtUtc:yyyyMM}-{suffix}";

        var linesToBuild = customLines is { Count: > 0 }
            ? customLines
            : new[]
            {
                (
                    InvoiceLineCategory.SUBSCRIPTION,
                    "Standard Plan — Monthly Software Subscription",
                    1,
                    subscription.MonthlyFee
                )
            };

        var builtItems = new List<InvoiceLineItem>(linesToBuild.Count);
        Money? runningTotal = null;

        foreach (var line in linesToBuild)
        {
            if (line.Category != InvoiceLineCategory.SUBSCRIPTION)
            {
                throw new DomainException(
                    "INVALID_SOFTWARE_INVOICE_CATEGORY",
                    $"Software invoices may only contain SUBSCRIPTION line items; received '{line.Category}'.");
            }

            var item = new InvoiceLineItem(
                Guid.CreateVersion7(),
                subscription.TenantId,
                invoiceId,
                line.Category,
                line.Description,
                line.Quantity,
                line.UnitAmount);

            runningTotal = runningTotal is null
                ? item.LineTotal
                : runningTotal + item.LineTotal;

            builtItems.Add(item);
        }

        var total = runningTotal ?? throw new DomainException("EMPTY_INVOICE", "Invoice must contain at least one line item.");

        var invoice = new SoftwareInvoice(
            invoiceId,
            subscription.TenantId,
            subscription.Id,
            invoiceNumber,
            InvoiceType.SOFTWARE,
            total,
            issuedAtUtc,
            issuedAtUtc.AddDays(30));

        invoice._lineItems.AddRange(builtItems);

        invoice.RaiseDomainEvent(new SoftwareInvoiceIssuedDomainEvent(
            Guid.CreateVersion7(),
            invoice.TenantId,
            invoice.Id,
            invoice.InvoiceNumber,
            invoice.TotalAmount.AmountMinorUnits,
            invoice.TotalAmount.Currency,
            issuedAtUtc));

        return invoice;
    }

    public void MarkPaid(DateTimeOffset paidAtUtc)
    {
        if (Status == InvoiceStatus.PAID)
        {
            return;
        }

        if (Status == InvoiceStatus.VOID)
        {
            throw new DomainException(
                "INVOICE_VOID_CANNOT_BE_PAID",
                $"Void software invoice '{InvoiceNumber}' cannot be marked PAID.",
                httpStatusCode: 409);
        }

        Status = InvoiceStatus.PAID;
    }
}
