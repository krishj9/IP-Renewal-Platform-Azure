using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Entities;

public sealed class RenewalInvoiceLineItem : Entity<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid InvoiceId { get; private set; }
    public RenewalInvoiceLineCategory Category { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public int Quantity { get; private set; }
    public Money UnitAmount { get; private set; } = Money.Zero("USD");
    public Money LineTotal { get; private set; } = Money.Zero("USD");

    private RenewalInvoiceLineItem()
    {
    }

    private RenewalInvoiceLineItem(
        Guid id,
        Guid tenantId,
        Guid invoiceId,
        RenewalInvoiceLineCategory category,
        string description,
        int quantity,
        Money unitAmount) : base(id)
    {
        TenantId = tenantId;
        InvoiceId = invoiceId;
        Category = category;
        Description = description;
        Quantity = quantity;
        UnitAmount = unitAmount;
        LineTotal = unitAmount.Multiply(quantity);
    }

    public static RenewalInvoiceLineItem Create(
        Guid tenantId,
        Guid invoiceId,
        RenewalInvoiceLineCategory category,
        string description,
        int quantity,
        Money unitAmount)
    {
        if (tenantId == Guid.Empty || invoiceId == Guid.Empty)
        {
            throw new DomainException("INVALID_LINE_ITEM_REF", "TenantId and InvoiceId are required.");
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            throw new DomainException("INVALID_LINE_DESCRIPTION", "Line item description is required.");
        }

        if (quantity <= 0)
        {
            throw new DomainException("INVALID_QUANTITY", "Quantity must be positive.");
        }

        return new RenewalInvoiceLineItem(
            Guid.CreateVersion7(),
            tenantId,
            invoiceId,
            category,
            description.Trim(),
            quantity,
            unitAmount);
    }
}
