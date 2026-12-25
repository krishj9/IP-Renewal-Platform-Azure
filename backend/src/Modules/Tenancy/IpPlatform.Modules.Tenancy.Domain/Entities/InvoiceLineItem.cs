using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Domain.Enums;

namespace IpPlatform.Modules.Tenancy.Domain.Entities;

public sealed class InvoiceLineItem : Entity<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid InvoiceId { get; private set; }
    public InvoiceLineCategory Category { get; private set; }
    public string Description { get; private set; } = string.Empty;
    public int Quantity { get; private set; }
    public Money UnitAmount { get; private set; } = Money.Usd(0);
    public Money LineTotal { get; private set; } = Money.Usd(0);

    private InvoiceLineItem()
    {
    }

    internal InvoiceLineItem(
        Guid id,
        Guid tenantId,
        Guid invoiceId,
        InvoiceLineCategory category,
        string description,
        int quantity,
        Money unitAmount) : base(id)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Line item tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            throw new DomainException("INVALID_LINE_DESCRIPTION", "Line item description is required.");
        }

        if (quantity <= 0)
        {
            throw new DomainException("INVALID_QUANTITY", "Line item quantity must be greater than zero.");
        }

        TenantId = tenantId;
        InvoiceId = invoiceId;
        Category = category;
        Description = description.Trim();
        Quantity = quantity;
        UnitAmount = unitAmount;
        LineTotal = unitAmount.Multiply(quantity);
    }
}
