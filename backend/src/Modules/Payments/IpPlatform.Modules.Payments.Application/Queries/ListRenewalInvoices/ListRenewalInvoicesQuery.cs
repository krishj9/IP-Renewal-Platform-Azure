using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListRenewalInvoices;

public sealed record ListRenewalInvoicesQuery : IRequest<IReadOnlyList<RenewalInvoiceDto>>;

public sealed class ListRenewalInvoicesQueryHandler(
    IRequestContext requestContext,
    IRenewalInvoiceRepository invoiceRepository)
    : IRequestHandler<ListRenewalInvoicesQuery, IReadOnlyList<RenewalInvoiceDto>>
{
    public async Task<IReadOnlyList<RenewalInvoiceDto>> Handle(ListRenewalInvoicesQuery query, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 400);
        }

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.FinanceApprover))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Listing invoices requires role '{Roles.CompanyAdmin}' or '{Roles.FinanceApprover}'.",
                httpStatusCode: 403);
        }

        var invoices = await invoiceRepository.ListByTenantAsync(tenantId, ct);
        return invoices.Select(i => i.ToDto()).ToList();
    }
}
