using IpPlatform.Modules.Payments.Application.Commands.ReconcileReceipt;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.CheckPtoStatus;

public sealed record CheckPtoStatusCommand(
    Guid TenantId,
    Guid RenewalOrderId,
    Guid PtoTransactionId,
    string Channel,
    string IdempotencyKey) : IRequest<bool>;

/// <summary>
/// Golden Rule #3: Status check ONLY on timeout — NEVER re-submits a new payment.
/// </summary>
public sealed class CheckPtoStatusCommandHandler(
    IRenewalOrderRepository orderRepository,
    IPtoGatewayResolver gatewayResolver,
    ISender sender)
    : IRequestHandler<CheckPtoStatusCommand, bool>
{
    public async Task<bool> Handle(CheckPtoStatusCommand command, CancellationToken ct)
    {
        var order = await orderRepository.GetByIdAsync(command.RenewalOrderId, command.TenantId, ct);
        if (order is null || order.Status != RenewalOrderStatus.AWAITING_CONFIRMATION)
        {
            return false;
        }

        if (!Enum.TryParse<PtoChannel>(command.Channel, ignoreCase: true, out var channel))
        {
            return false;
        }

        var gateway = gatewayResolver.Resolve(channel);
        var status = await gateway.CheckStatusAsync(command.IdempotencyKey, ct);
        if (!status.IsConfirmed)
        {
            // Keep AWAITING_CONFIRMATION with Ops ticket open — zero auto-retry!
            return false;
        }

        await sender.Send(new ReconcileReceiptCommand(
            command.TenantId,
            order.Id,
            command.PtoTransactionId,
            status.ExternalReference ?? $"CHK-{command.IdempotencyKey}",
            status.ActualPtoFee ?? order.QuotedPtoFee,
            status.ActualAgentFee ?? order.QuotedAgentFee,
            status.ReceiptPdfBytes,
            status.ReceiptFileName,
            ExistingReceiptDocumentId: null,
            AllowFeeVariance: false,
            ActorId: "system-status-checker"), ct);

        return true;
    }
}
