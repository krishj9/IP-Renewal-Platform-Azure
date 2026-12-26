using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.CheckPtoStatus;
using IpPlatform.Modules.Payments.Application.Commands.CreateRenewalOrder;
using IpPlatform.Modules.Payments.Application.Commands.DispatchRenewal;
using IpPlatform.Modules.Payments.Application.Commands.InquirePaymentRailStatus;
using MassTransit;
using MediatR;

namespace IpPlatform.Modules.Payments.Infrastructure.Messaging;

public sealed class DocketEventVerifiedConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<DocketEventVerifiedIntegrationEvent>
{
    public async Task Consume(ConsumeContext<DocketEventVerifiedIntegrationEvent> context)
    {
        var msg = context.Message;
        requestContextSetter.Populate(
            msg.TenantId,
            "system-renewal-quoter",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(new CreateRenewalOrderFromDocketCommand(
            msg.TenantId,
            msg.DocketEventId,
            msg.AssetId,
            msg.AssetType,
            msg.JurisdictionCode,
            msg.WindowLabel,
            msg.DueDate,
            msg.GraceEndDate), context.CancellationToken);
    }
}

public sealed class RenewalApprovedConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<RenewalApprovedIntegrationEvent>
{
    public async Task Consume(ConsumeContext<RenewalApprovedIntegrationEvent> context)
    {
        var msg = context.Message;
        requestContextSetter.Populate(
            msg.TenantId,
            "system-payment-dispatcher",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(new DispatchRenewalCommand(
            msg.TenantId,
            msg.RenewalOrderId,
            AllowBulkSingleDispatch: false), context.CancellationToken);
    }
}

public sealed class CheckPtoStatusConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<CheckPtoStatusIntegrationEvent>
{
    public async Task Consume(ConsumeContext<CheckPtoStatusIntegrationEvent> context)
    {
        var msg = context.Message;
        requestContextSetter.Populate(
            msg.TenantId,
            "system-status-checker",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(new CheckPtoStatusCommand(
            msg.TenantId,
            msg.RenewalOrderId,
            msg.PtoTransactionId,
            msg.Channel,
            msg.IdempotencyKey), context.CancellationToken);
    }
}

public sealed class CheckPaymentRailStatusConsumer(
    IRequestContextSetter requestContextSetter,
    ISender sender) : IConsumer<CheckPaymentRailStatusIntegrationEvent>
{
    public async Task Consume(ConsumeContext<CheckPaymentRailStatusIntegrationEvent> context)
    {
        var msg = context.Message;
        requestContextSetter.Populate(
            msg.TenantId,
            "system-rail-status-checker",
            Roles.System,
            msg.EventId.ToString("N"));

        await sender.Send(new InquirePaymentRailStatusCommand(
            msg.TenantId,
            msg.PaymentInstructionId,
            msg.Rail,
            msg.IdempotencyKey), context.CancellationToken);
    }
}
