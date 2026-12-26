using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Application.Commands.MarkSoftwareInvoicePaid;
using MassTransit;
using MediatR;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Messaging;

public sealed class InvoiceFundedConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<InvoiceFundedIntegrationEvent>
{
    public async Task Consume(ConsumeContext<InvoiceFundedIntegrationEvent> context)
    {
        var msg = context.Message;
        if (!string.Equals(msg.InvoiceKind, "SOFTWARE", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        requestContextSetter.Populate(
            msg.TenantId,
            "system-invoice-settler",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(
            new MarkSoftwareInvoicePaidCommand(msg.TenantId, msg.InvoiceId, msg.OccurredAtUtc),
            context.CancellationToken);
    }
}
