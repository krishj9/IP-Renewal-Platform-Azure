using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Queries.ListPaymentInstructions;

public sealed record ListPaymentInstructionsQuery : IRequest<IReadOnlyList<PaymentInstructionDto>>;

public sealed class ListPaymentInstructionsQueryHandler(
    IRequestContext requestContext,
    IPaymentInstructionRepository instructionRepository)
    : IRequestHandler<ListPaymentInstructionsQuery, IReadOnlyList<PaymentInstructionDto>>
{
    public async Task<IReadOnlyList<PaymentInstructionDto>> Handle(
        ListPaymentInstructionsQuery request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var items = await instructionRepository.ListByTenantAsync(tenantId, ct);
        return items.Select(x => x.ToDto()).ToList();
    }
}
