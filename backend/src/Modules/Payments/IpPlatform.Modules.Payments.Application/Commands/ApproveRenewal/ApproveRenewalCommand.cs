using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.ApproveRenewal;

public sealed record ApproveRenewalCommand(Guid RenewalOrderId) : IRequest<RenewalOrderDto>;

public sealed class ApproveRenewalCommandHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IPaymentsUnitOfWork unitOfWork)
    : IRequestHandler<ApproveRenewalCommand, RenewalOrderDto>
{
    public async Task<RenewalOrderDto> Handle(ApproveRenewalCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 403);
        }

        // Golden Rule #1: Finance Approver role strictly mandatory.
        if (!string.Equals(requestContext.Role, Roles.FinanceApprover, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Approving a renewal payment requires role '{Roles.FinanceApprover}'.",
                httpStatusCode: 403);
        }

        var order = await orderRepository.GetByIdAsync(command.RenewalOrderId, tenantId, ct);
        if (order is null)
        {
            throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Renewal order was not found for this tenant.", httpStatusCode: 404);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        order.Approve(requestContext.ActorId, nowUtc);

        await unitOfWork.EnqueueAsync(new RenewalApprovedIntegrationEvent(
            Guid.CreateVersion7(),
            tenantId,
            order.Id,
            order.Channel.ToString(),
            order.AttemptCount + 1,
            requestContext.ActorId,
            nowUtc), ct);

        // Single atomic transaction: RenewalOrder APPROVED + OutboxMessage + ops.audit_entries
        await unitOfWork.SaveChangesAsync(ct);

        var txs = await transactionRepository.ListByOrderIdsAsync(tenantId, [order.Id], ct);
        return order.ToDto(txs.Select(t => t.ToDto()).ToList());
    }
}
