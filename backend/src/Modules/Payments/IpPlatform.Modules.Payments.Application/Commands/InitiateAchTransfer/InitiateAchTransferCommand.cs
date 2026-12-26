using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.InitiateAchTransfer;

public sealed record InitiateAchTransferCommand(
    Guid InstrumentId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    string? InvoiceKind,
    string? SecCode,
    long AmountMinorUnits,
    string Currency,
    string? Direction) : IRequest<PaymentInstructionDto>;

public sealed class InitiateAchTransferCommandHandler(
    IRequestContext requestContext,
    ITenantPaymentInstrumentRepository instrumentRepository,
    IRenewalOrderRepository orderRepository,
    IRenewalInvoiceRepository invoiceRepository,
    IPaymentInstructionRepository instructionRepository,
    IPaymentRailResolver railResolver,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<InitiateAchTransferCommand, PaymentInstructionDto>
{
    public async Task<PaymentInstructionDto> Handle(InitiateAchTransferCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.FinanceApprover or Roles.CompanyAdmin or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Initiating a corporate ACH transfer requires FINANCE_APPROVER or COMPANY_ADMIN role.",
                httpStatusCode: 403);
        }

        // Enforces B2B-only CCD / CTX SEC codes (rejects consumer PPD / WEB).
        var secCode = AchSecCode.Create(request.SecCode);

        var instrument = await instrumentRepository.GetByIdAsync(request.InstrumentId, tenantId, ct);
        if (instrument is null)
        {
            throw new DomainException("PAYMENT_INSTRUMENT_NOT_FOUND", "Payment instrument was not found for this tenant.", 404);
        }

        instrument.EnsureUsableForPayment(PaymentRail.ACH_API);

        var dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        if (request.RenewalOrderId.HasValue)
        {
            var order = await orderRepository.GetByIdAsync(request.RenewalOrderId.Value, tenantId, ct);
            if (order is null)
            {
                throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Renewal order was not found for this tenant.", 404);
            }

            if (order.Status is RenewalOrderStatus.ESTIMATED or RenewalOrderStatus.INSTRUCTED_PAY or RenewalOrderStatus.INSTRUCTED_LAPSE)
            {
                throw new DomainException(
                    "FINANCE_APPROVAL_REQUIRED",
                    $"Cannot initiate ACH funding for renewal order in status '{order.Status}'. Finance approval is required first.",
                    httpStatusCode: 409);
            }

            dueDate = order.DueDate;
        }

        if (request.InvoiceId.HasValue &&
            string.Equals(request.InvoiceKind ?? "RENEWAL", "RENEWAL", StringComparison.OrdinalIgnoreCase))
        {
            var invoice = await invoiceRepository.GetByIdAsync(request.InvoiceId.Value, tenantId, ct);
            if (invoice is null)
            {
                throw new DomainException("INVOICE_NOT_FOUND", "Renewal invoice was not found for this tenant.", 404);
            }
        }

        var direction = Enum.TryParse<PaymentDirection>(request.Direction?.Trim(), ignoreCase: true, out var parsedDir)
            ? parsedDir
            : PaymentDirection.INBOUND_COLLECTION;

        var nowUtc = DateTimeOffset.UtcNow;
        var amount = Money.FromMinorUnits(request.AmountMinorUnits, request.Currency);

        var instruction = PaymentInstruction.CreateForAch(
            tenantId,
            instrument.Id,
            request.RenewalOrderId,
            request.InvoiceId,
            request.InvoiceKind,
            direction,
            secCode,
            amount,
            nowUtc);

        var (achKey, achAttempt) = instruction.BeginAchSubmit(nowUtc);
        await instructionRepository.AddAsync(instruction, ct);

        // Durable QUEUED state + unique IdempotencyKey committed before network call.
        await unitOfWork.SaveChangesAsync(ct);

        var adapter = railResolver.Resolve(PaymentRail.ACH_API);
        var railRequest = new PaymentRailRequest(
            tenantId,
            instruction.Id,
            instruction.RenewalOrderId,
            instruction.InvoiceId,
            PaymentRail.ACH_API,
            instruction.Direction,
            achKey,
            instruction.Amount,
            instrument.ExternalToken,
            secCode.Value,
            StatementDescriptor: "IP RENEWAL",
            RemittanceReference: (instruction.InvoiceId ?? instruction.RenewalOrderId ?? instruction.Id).ToString("N"));

        try
        {
            var result = await adapter.AuthorizeOrSubmitAsync(railRequest, ct);
            var afterUtc = DateTimeOffset.UtcNow;

            if (result.Outcome == PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT)
            {
                // Golden Rule #2: 202 Accepted from ODFI is NEVER CONFIRMED_PAID / FINALIZED.
                instruction.MarkAchAcceptedByOdfi(
                    achAttempt,
                    result.ExternalTransactionId ?? $"ach_{instruction.Id:N}",
                    result.NetworkAuthOrTraceNumber,
                    afterUtc);
                await unitOfWork.SaveChangesAsync(ct);
            }
            else if (result.Outcome == PaymentAttemptOutcome.RETURNED &&
                     !string.IsNullOrWhiteSpace(result.FailureOrReturnCode))
            {
                var reason = AchReturnReason.Parse(result.FailureOrReturnCode);
                instruction.MarkAchReturned(reason, result.FailureDetail, afterUtc);

                if (reason.BlocksCorporateDebitFilter)
                {
                    instrument.MarkDebitFilterBlocked(result.FailureDetail ?? reason.Description, afterUtc);
                }
                else if (reason.InvalidatesInstrument)
                {
                    instrument.Invalidate($"{reason.Code}: {reason.Description}", afterUtc);
                }

                await unitOfWork.SaveChangesAsync(ct);

                var ticketCategory = reason.Code switch
                {
                    "R29" => "ACH_DEBIT_FILTER_R29",
                    "R02" => "ACH_RETURN_R02",
                    "R01" => "ACH_RETURN_R01",
                    _ => "ACH_RETURN_INVALID_ACCOUNT"
                };

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    instruction.RenewalOrderId ?? instruction.Id,
                    PtoTransactionId: null,
                    Channel: PaymentRail.ACH_API.ToString(),
                    Category: ticketCategory,
                    DueDate: reason.Code is "R29" or "R02"
                        ? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3))
                        : dueDate,
                    Summary: $"ACH {reason.Code} Return ({reason.Description})",
                    Detail: result.FailureDetail ?? reason.Description), ct);
            }
            else
            {
                instruction.MarkAwaitingGatewayConfirmation(achAttempt, result.FailureDetail ?? "Awaiting ODFI confirmation.", afterUtc);
                await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                    Guid.CreateVersion7(),
                    tenantId,
                    instruction.Id,
                    PaymentRail.ACH_API.ToString(),
                    achKey.Value,
                    afterUtc), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
        }
        catch (TimeoutException ex)
        {
            var timeoutUtc = DateTimeOffset.UtcNow;
            instruction.MarkAwaitingGatewayConfirmation(achAttempt, ex.Message, timeoutUtc);
            await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                Guid.CreateVersion7(),
                tenantId,
                instruction.Id,
                PaymentRail.ACH_API.ToString(),
                achKey.Value,
                timeoutUtc), ct);
            await unitOfWork.SaveChangesAsync(ct);

            await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                tenantId,
                instruction.RenewalOrderId ?? instruction.Id,
                PtoTransactionId: null,
                Channel: PaymentRail.ACH_API.ToString(),
                Category: "PAYMENT_RAIL_TIMEOUT",
                DueDate: dueDate,
                Summary: "ACH ODFI API timed out — zero auto-retry",
                Detail: $"{ex.Message} Status inquiry scheduled for '{achKey.Value}'."), ct);
        }

        return instruction.ToDto();
    }
}
