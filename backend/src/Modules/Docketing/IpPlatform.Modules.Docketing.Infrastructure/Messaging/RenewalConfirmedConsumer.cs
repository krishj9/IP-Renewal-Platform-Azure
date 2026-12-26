using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Commands.RollOverDocket;
using MassTransit;
using MediatR;

namespace IpPlatform.Modules.Docketing.Infrastructure.Messaging;

public sealed class RenewalConfirmedConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<RenewalConfirmedIntegrationEvent>
{
    public async Task Consume(ConsumeContext<RenewalConfirmedIntegrationEvent> context)
    {
        var msg = context.Message;
        requestContextSetter.Populate(
            msg.TenantId,
            "system-docket-rollover",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(
            new RollOverDocketCommand(
                msg.TenantId,
                msg.AssetId,
                msg.WindowLabel,
                msg.CompletedDueDate),
            context.CancellationToken);
    }
}
