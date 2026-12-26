using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.InstructRenewal;

public sealed record InstructRenewalCommand(
    Guid RenewalOrderId,
    string Decision) : IRequest<RenewalOrderDto>;

public sealed class InstructRenewalCommandHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IPaymentsUnitOfWork unitOfWork)
    : IRequestHandler<InstructRenewalCommand, RenewalOrderDto>
{
    public async Task<RenewalOrderDto> Handle(InstructRenewalCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 403);
        }

        if (!string.Equals(requestContext.Role, Roles.IpManager, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Instructing a renewal decision requires role '{Roles.IpManager}'.",
                httpStatusCode: 403);
        }

        if (!Enum.TryParse<RenewalInstructionDecision>(command.Decision?.Trim(), ignoreCase: true, out var decision))
        {
            throw new DomainException(
                "INVALID_DECISION",
                "Decision must be 'PAY' or 'LAPSE'.",
                httpStatusCode: 400);
        }

        var order = await orderRepository.GetByIdAsync(command.RenewalOrderId, tenantId, ct);
        if (order is null)
        {
            throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Renewal order was not found for this tenant.", httpStatusCode: 404);
        }

        order.Instruct(decision, requestContext.ActorId, DateTimeOffset.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);

        var txs = await transactionRepository.ListByOrderIdsAsync(tenantId, [order.Id], ct);
        return order.ToDto(txs.Select(t => t.ToDto()).ToList());
    }
}
