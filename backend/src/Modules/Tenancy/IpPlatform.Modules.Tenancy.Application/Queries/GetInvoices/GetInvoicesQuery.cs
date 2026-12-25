using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using IpPlatform.Modules.Tenancy.Application.Ports;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Tenancy.Application.Queries.GetInvoices;

public sealed record GetInvoicesQuery(string? InvoiceType = null) : IRequest<IReadOnlyList<InvoiceDto>>;

public sealed class GetInvoicesQueryHandler(
    IRequestContext requestContext,
    ISoftwareInvoiceRepository invoiceRepository)
    : IRequestHandler<GetInvoicesQuery, IReadOnlyList<InvoiceDto>>
{
    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal)
    {
        Roles.CompanyAdmin,
        Roles.FinanceApprover
    };

    public async Task<IReadOnlyList<InvoiceDto>> Handle(
        GetInvoicesQuery query,
        CancellationToken ct)
    {
        if (!requestContext.TenantId.HasValue || requestContext.TenantId.Value == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' with a valid UUID is required.",
                httpStatusCode: 400);
        }

        if (!AllowedRoles.Contains(requestContext.Role))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Listing invoices requires role '{Roles.CompanyAdmin}' or '{Roles.FinanceApprover}'.",
                httpStatusCode: 403);
        }

        string? normalizedType = null;
        if (!string.IsNullOrWhiteSpace(query.InvoiceType))
        {
            if (!Enum.TryParse<InvoiceType>(query.InvoiceType.Trim(), ignoreCase: true, out var parsedType))
            {
                throw new DomainException(
                    "INVALID_INVOICE_TYPE",
                    $"Invalid invoice type '{query.InvoiceType}'. Allowed values: SOFTWARE, RENEWAL.",
                    httpStatusCode: 400);
            }

            normalizedType = parsedType.ToString();
        }

        var invoices = await invoiceRepository.ListByTenantAsync(
            requestContext.TenantId.Value,
            normalizedType,
            ct);

        return invoices.Select(inv => new InvoiceDto(
            inv.Id,
            inv.TenantId,
            inv.SubscriptionId,
            inv.InvoiceNumber,
            inv.InvoiceType.ToString(),
            inv.Status.ToString(),
            inv.TotalAmount.AmountMinorUnits,
            inv.TotalAmount.Currency,
            inv.IssuedAtUtc,
            inv.DueAtUtc,
            inv.LineItems.Select(li => new InvoiceLineItemDto(
                li.Id,
                li.Category.ToString(),
                li.Description,
                li.Quantity,
                li.UnitAmount.AmountMinorUnits,
                li.LineTotal.AmountMinorUnits,
                li.UnitAmount.Currency)).ToList())).ToList();
    }
}
