using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.ProcessPaymentWebhook;

public sealed record ProcessPaymentWebhookCommand(
    string Provider,
    string ProviderEventId,
    string EventType,
    string PayloadSha256,
    string RawPayloadJson,
    string? IdempotencyKey,
    string? ExternalTransactionId,
    long? ProcessorFeeMinorUnits,
    string? NetworkReference,
    string? ReturnOrDisputeCode,
    long? DisputeFeeMinorUnits,
    string? Detail) : IRequest<WebhookProcessResultDto>;

public sealed class ProcessPaymentWebhookCommandHandler(
    IRequestContextSetter requestContextSetter,
    IInboundWebhookInboxStore webhookInboxStore,
    IPaymentInstructionRepository instructionRepository,
    ITenantPaymentInstrumentRepository instrumentRepository,
    IRenewalInvoiceRepository renewalInvoiceRepository,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<ProcessPaymentWebhookCommand, WebhookProcessResultDto>
{
    public async Task<WebhookProcessResultDto> Handle(ProcessPaymentWebhookCommand request, CancellationToken ct)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        var provider = request.Provider.Trim().ToLowerInvariant();
        var eventId = request.ProviderEventId.Trim();
        var eventType = request.EventType.Trim().ToLowerInvariant();

        // Fast-path idempotent webhook inbox check before mutating domain state.
        if (await webhookInboxStore.ExistsAsync(provider, eventId, ct))
        {
            return new WebhookProcessResultDto(
                provider,
                eventId,
                eventType,
                DuplicateIgnored: true,
                PaymentInstructionId: null,
                ResultingStatus: "DUPLICATE_IGNORED",
                ExceptionTicketId: null);
        }

        Domain.Aggregates.PaymentInstruction? instruction = null;
        if (!string.IsNullOrWhiteSpace(request.IdempotencyKey))
        {
            instruction = await instructionRepository.GetByIdempotencyKeyAsync(request.IdempotencyKey.Trim(), ct);
        }

        if (instruction is null && !string.IsNullOrWhiteSpace(request.ExternalTransactionId))
        {
            instruction = await instructionRepository.GetByExternalTransactionIdAsync(request.ExternalTransactionId.Trim(), ct);
        }

        if (instruction is null)
        {
            throw new DomainException(
                "WEBHOOK_TARGET_NOT_FOUND",
                $"No payment instruction matched webhook event '{eventId}' (idempotency_key='{request.IdempotencyKey}', external_id='{request.ExternalTransactionId}').",
                httpStatusCode: 404);
        }

        // Stage the inbox row inside the same Unit of Work transaction as the domain + outbox + audit writes.
        await webhookInboxStore.StageAsync(
            provider,
            eventId,
            eventType,
            request.PayloadSha256,
            request.RawPayloadJson,
            nowUtc,
            ct);

        // Bind tenant context from the resolved aggregate so AuditSaveChangesInterceptor and tenant-scoped queries execute cleanly.
        requestContextSetter.Populate(
            instruction.TenantId,
            $"webhook:{provider}",
            Roles.System,
            eventId);

        Guid? ticketId = null;

        switch (eventType)
        {
            case "payment_intent.captured":
                instruction.MarkCardCaptured(
                    request.ExternalTransactionId,
                    request.ProcessorFeeMinorUnits,
                    request.NetworkReference,
                    nowUtc);
                await MarkLinkedInvoicePaidAsync(instruction, nowUtc, ct);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case "payment.settled":
                if (instruction.Rail == PaymentRail.ACH_API)
                {
                    instruction.MarkAchSettledProvisional(request.ExternalTransactionId, nowUtc);
                }
                else
                {
                    instruction.MarkCardCaptured(
                        request.ExternalTransactionId,
                        request.ProcessorFeeMinorUnits,
                        request.NetworkReference,
                        nowUtc);
                }
                await MarkLinkedInvoicePaidAsync(instruction, nowUtc, ct);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case "payment.failed":
                var failCode = request.ReturnOrDisputeCode ?? "card_declined";
                var failDetail = request.Detail ?? $"Payment failed at gateway ({failCode}).";
                var isHard = failCode is "stolen_card" or "invalid_account" or "pickup_card";
                instruction.MarkDeclined(attempt: null, isHard, failCode, failDetail, nowUtc);
                await unitOfWork.SaveChangesAsync(ct);

                var failTicket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    instruction.TenantId,
                    instruction.RenewalOrderId ?? instruction.Id,
                    PtoTransactionId: null,
                    Channel: instruction.Rail.ToString(),
                    Category: "PAYMENT_RAIL_DECLINED",
                    DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
                    Summary: $"Payment Gateway Failure ({failCode}) on instruction {instruction.Id:N}",
                    Detail: failDetail), ct);
                ticketId = failTicket.Id;
                break;

            case "charge.dispute.created":
                var disputeCode = request.ReturnOrDisputeCode ?? "fraudulent";
                var disputeFee = request.DisputeFeeMinorUnits ?? 1_500L;
                var disputeDetail = request.Detail ?? $"Chargeback opened ({disputeCode}) with dispute fee {disputeFee} minor units.";
                instruction.MarkDisputed(disputeCode, disputeFee, disputeDetail, nowUtc);
                await unitOfWork.SaveChangesAsync(ct);

                var disputeTicket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    instruction.TenantId,
                    instruction.RenewalOrderId ?? instruction.Id,
                    PtoTransactionId: null,
                    Channel: instruction.Rail.ToString(),
                    Category: "CARD_CHARGEBACK",
                    DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
                    Summary: $"CRITICAL: Card Chargeback ({disputeCode}) on instruction {instruction.Id:N}",
                    Detail: $"{disputeDetail} Attach approval audit trail and PTO receipt PDF as compelling evidence."), ct);
                ticketId = disputeTicket.Id;
                break;

            case "ach.transfer.settled":
                instruction.MarkAchSettledProvisional(request.ExternalTransactionId, nowUtc);
                await MarkLinkedInvoicePaidAsync(instruction, nowUtc, ct);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case "ach.transfer.returned":
            case "ach.returned":
                var returnReason = AchReturnReason.Parse(request.ReturnOrDisputeCode ?? "R01");
                var returnDetail = request.Detail ?? $"{returnReason.Code}: {returnReason.Description}";
                instruction.MarkAchReturned(returnReason, returnDetail, nowUtc);

                var returnInstrument = await instrumentRepository.GetByIdAsync(instruction.InstrumentId, instruction.TenantId, ct);
                if (returnInstrument is not null)
                {
                    if (returnReason.BlocksCorporateDebitFilter)
                    {
                        returnInstrument.MarkDebitFilterBlocked(returnDetail, nowUtc);
                    }
                    else if (returnReason.InvalidatesInstrument)
                    {
                        returnInstrument.Invalidate($"{returnReason.Code}: {returnReason.Description}", nowUtc);
                    }
                }

                await unitOfWork.SaveChangesAsync(ct);

                var category = returnReason.Code switch
                {
                    "R29" => "ACH_DEBIT_FILTER_R29",
                    "R02" => "ACH_RETURN_R02",
                    "R01" => "ACH_RETURN_R01",
                    _ => "ACH_RETURN_INVALID_ACCOUNT"
                };

                var dueDateForSla = returnReason.Code is "R29" or "R02" or "R03" or "R04" or "R10"
                    ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3))
                    : DateOnly.FromDateTime(DateTime.UtcNow.AddDays(14));

                var returnTicket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    instruction.TenantId,
                    instruction.RenewalOrderId ?? instruction.Id,
                    PtoTransactionId: null,
                    Channel: instruction.Rail.ToString(),
                    Category: category,
                    DueDate: dueDateForSla,
                    Summary: $"ACH {returnReason.Code} Return ({returnReason.Description})",
                    Detail: returnReason.Code == "R29"
                        ? $"{returnDetail} Zero auto-retry permitted. Tenant must allowlist Company ID in corporate ACH Debit Filter."
                        : returnDetail), ct);
                ticketId = returnTicket.Id;
                break;

            case "ach.transfer.noc":
                var nocReason = AchReturnReason.Parse(request.ReturnOrDisputeCode ?? "C01");
                if (!nocReason.IsNoc)
                {
                    throw new DomainException("INVALID_NOC_CODE", $"Code '{nocReason.Code}' is not a NACHA NOC code.", 400);
                }

                var nocDetail = request.Detail ?? $"{nocReason.Code}: {nocReason.Description}";
                var nocInstrument = await instrumentRepository.GetByIdAsync(instruction.InstrumentId, instruction.TenantId, ct);
                nocInstrument?.FlagNocUpdateRequired(nocReason.Code, nocDetail, nowUtc);
                await unitOfWork.SaveChangesAsync(ct);

                var nocTicket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    instruction.TenantId,
                    instruction.RenewalOrderId ?? instruction.Id,
                    PtoTransactionId: null,
                    Channel: instruction.Rail.ToString(),
                    Category: "ACH_NOC_RECEIVED",
                    DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(45)),
                    Summary: $"ACH Notification of Change ({nocReason.Code}) — update vault token within 6 banking days",
                    Detail: nocDetail), ct);
                ticketId = nocTicket.Id;
                break;

            default:
                throw new DomainException(
                    "UNSUPPORTED_WEBHOOK_EVENT_TYPE",
                    $"Unsupported webhook event type '{eventType}'.",
                    httpStatusCode: 400);
        }

        return new WebhookProcessResultDto(
            provider,
            eventId,
            eventType,
            DuplicateIgnored: false,
            PaymentInstructionId: instruction.Id,
            ResultingStatus: instruction.Status.ToString(),
            ExceptionTicketId: ticketId);
    }

    private async Task MarkLinkedInvoicePaidAsync(
        Domain.Aggregates.PaymentInstruction instruction,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        if (!instruction.InvoiceId.HasValue)
        {
            return;
        }

        if (string.Equals(instruction.InvoiceKind, "SOFTWARE", StringComparison.OrdinalIgnoreCase))
        {
            await unitOfWork.EnqueueAsync(new InvoiceFundedIntegrationEvent(
                Guid.CreateVersion7(),
                instruction.TenantId,
                instruction.InvoiceId.Value,
                "SOFTWARE",
                instruction.Id,
                instruction.Amount.AmountMinorUnits,
                instruction.Amount.Currency,
                nowUtc), ct);
            return;
        }

        var renewalInvoice = await renewalInvoiceRepository.GetByIdAsync(instruction.InvoiceId.Value, instruction.TenantId, ct);
        renewalInvoice?.MarkPaid(nowUtc);
    }
}
