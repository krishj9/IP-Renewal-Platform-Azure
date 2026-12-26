using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListDisbursementBatches;

public sealed record ListDisbursementBatchesQuery : IRequest<IReadOnlyList<DisbursementBatchDto>>;

public sealed class ListDisbursementBatchesQueryHandler(
    IRequestContext requestContext,
    IDisbursementBatchRepository batchRepository)
    : IRequestHandler<ListDisbursementBatchesQuery, IReadOnlyList<DisbursementBatchDto>>
{
    public async Task<IReadOnlyList<DisbursementBatchDto>> Handle(
        ListDisbursementBatchesQuery request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var batches = await batchRepository.ListByTenantAsync(tenantId, ct);
        return batches.Select(b => b.ToDto()).ToList();
    }
}
