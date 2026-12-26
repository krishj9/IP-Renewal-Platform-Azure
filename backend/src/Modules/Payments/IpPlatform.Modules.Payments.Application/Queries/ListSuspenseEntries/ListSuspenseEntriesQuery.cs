using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListSuspenseEntries;

public sealed record ListSuspenseEntriesQuery : IRequest<IReadOnlyList<SuspenseLedgerEntryDto>>;

public sealed class ListSuspenseEntriesQueryHandler(
    IRequestContext requestContext,
    ISuspenseLedgerRepository suspenseRepository)
    : IRequestHandler<ListSuspenseEntriesQuery, IReadOnlyList<SuspenseLedgerEntryDto>>
{
    public async Task<IReadOnlyList<SuspenseLedgerEntryDto>> Handle(ListSuspenseEntriesQuery request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var entries = await suspenseRepository.ListByTenantAsync(tenantId, ct);
        return entries.Select(e => e.ToDto()).ToList();
    }
}
