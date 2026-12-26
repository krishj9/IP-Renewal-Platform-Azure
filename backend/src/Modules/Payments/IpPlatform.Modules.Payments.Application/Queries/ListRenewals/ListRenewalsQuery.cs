using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListRenewals;

public sealed record ListRenewalsQuery : IRequest<IReadOnlyList<RenewalOrderDto>>;

public sealed class ListRenewalsQueryHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository)
    : IRequestHandler<ListRenewalsQuery, IReadOnlyList<RenewalOrderDto>>
{
    public async Task<IReadOnlyList<RenewalOrderDto>> Handle(ListRenewalsQuery query, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.IpManager or Roles.FinanceApprover or Roles.PlatformOps))
        {
            throw new DomainException("FORBIDDEN_ROLE", "A tenant-scoped user role is required to view renewals.", httpStatusCode: 403);
        }

        var orders = await orderRepository.ListByTenantAsync(tenantId, ct);
        if (orders.Count == 0)
        {
            return [];
        }

        var orderIds = orders.Select(o => o.Id).ToList();
        var transactions = await transactionRepository.ListByOrderIdsAsync(tenantId, orderIds, ct);
        var txByOrder = transactions
            .GroupBy(t => t.RenewalOrderId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<PtoTransactionDto>)g.OrderBy(t => t.AttemptNumber).Select(t => t.ToDto()).ToList());

        return orders
            .Select(o => o.ToDto(txByOrder.GetValueOrDefault(o.Id, [])))
            .ToList();
    }
}
