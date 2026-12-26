using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListPaymentInstruments;

public sealed record ListPaymentInstrumentsQuery : IRequest<IReadOnlyList<PaymentInstrumentDto>>;

public sealed class ListPaymentInstrumentsQueryHandler(
    IRequestContext requestContext,
    ITenantPaymentInstrumentRepository instrumentRepository)
    : IRequestHandler<ListPaymentInstrumentsQuery, IReadOnlyList<PaymentInstrumentDto>>
{
    public async Task<IReadOnlyList<PaymentInstrumentDto>> Handle(
        ListPaymentInstrumentsQuery request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var items = await instrumentRepository.ListByTenantAsync(tenantId, ct);
        return items.Select(x => x.ToDto()).ToList();
    }
}
