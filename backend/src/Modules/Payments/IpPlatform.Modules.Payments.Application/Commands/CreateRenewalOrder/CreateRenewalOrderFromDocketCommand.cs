using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Services;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.CreateRenewalOrder;

public sealed record CreateRenewalOrderFromDocketCommand(
    Guid TenantId,
    Guid DocketEventId,
    Guid AssetId,
    string AssetType,
    string JurisdictionCode,
    string WindowLabel,
    DateOnly DueDate,
    DateOnly GraceEndDate) : IRequest<RenewalOrderDto>;

public sealed class CreateRenewalOrderFromDocketCommandHandler(
    IRenewalOrderRepository orderRepository,
    IPaymentsUnitOfWork unitOfWork)
    : IRequestHandler<CreateRenewalOrderFromDocketCommand, RenewalOrderDto>
{
    public async Task<RenewalOrderDto> Handle(CreateRenewalOrderFromDocketCommand command, CancellationToken ct)
    {
        // Idempotent on (tenant_id, docket_event_id) for at-least-once Outbox delivery.
        var existing = await orderRepository.GetByDocketEventIdAsync(command.DocketEventId, command.TenantId, ct);
        if (existing is not null)
        {
            return existing.ToDto([]);
        }

        var channel = FeeScheduleCalculator.ResolveChannel(command.JurisdictionCode);
        var quote = FeeScheduleCalculator.CalculateQuote(
            command.AssetType,
            command.JurisdictionCode,
            command.WindowLabel);

        var order = RenewalOrder.CreateEstimated(
            command.TenantId,
            command.DocketEventId,
            command.AssetId,
            command.AssetType,
            command.JurisdictionCode,
            command.WindowLabel,
            command.DueDate,
            command.GraceEndDate,
            channel,
            quote,
            DateTimeOffset.UtcNow);

        await orderRepository.AddAsync(order, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return order.ToDto([]);
    }
}
