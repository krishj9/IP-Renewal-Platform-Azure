using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListPositivePayExceptions;

public sealed record ListPositivePayExceptionsQuery : IRequest<IReadOnlyList<PositivePayExceptionDto>>;

public sealed class ListPositivePayExceptionsQueryHandler(
    IRequestContext requestContext,
    IPositivePayExceptionRepository exceptionRepository)
    : IRequestHandler<ListPositivePayExceptionsQuery, IReadOnlyList<PositivePayExceptionDto>>
{
    public async Task<IReadOnlyList<PositivePayExceptionDto>> Handle(
        ListPositivePayExceptionsQuery request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var items = await exceptionRepository.ListByTenantAsync(tenantId, ct);
        return items.Select(x => x.ToDto()).ToList();
    }
}
