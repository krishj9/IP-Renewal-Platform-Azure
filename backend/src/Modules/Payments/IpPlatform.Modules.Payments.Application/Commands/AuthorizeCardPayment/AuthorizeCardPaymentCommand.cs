using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.AuthorizeCardPayment;

public sealed record AuthorizeCardPaymentCommand(
    Guid InstrumentId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    string? InvoiceKind,
    long AmountMinorUnits,
    string Currency,
    string? Direction,
    bool AutoCapture = false) : IRequest<PaymentInstructionDto>;

public sealed class AuthorizeCardPaymentCommandHandler(
    IRequestContext requestContext,
    ITenantPaymentInstrumentRepository instrumentRepository,
    IRenewalOrderRepository orderRepository,
    IRenewalInvoiceRepository invoiceRepository,
    IPaymentInstructionRepository instructionRepository,
    IPaymentRailResolver railResolver,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<AuthorizeCardPaymentCommand, PaymentInstructionDto>
{
    public async Task<PaymentInstructionDto> Handle(AuthorizeCardPaymentCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.FinanceApprover or Roles.CompanyAdmin or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Authorizing a card payment requires FINANCE_APPROVER or COMPANY_ADMIN role.",
                httpStatusCode: 403);
        }

        var instrument = await instrumentRepository.GetByIdAsync(request.InstrumentId, tenantId, ct);
        if (instrument is null)
        {
            throw new DomainException("PAYMENT_INSTRUMENT_NOT_FOUND", "Payment instrument was not found for this tenant.", 404);
        }

        instrument.EnsureUsableForPayment(PaymentRail.CREDIT_CARD_API);

        var dueDate = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(30));
        if (request.RenewalOrderId.HasValue)
        {
            var order = await orderRepository.GetByIdAsync(request.RenewalOrderId.Value, tenantId, ct);
            if (order is null)
            {
                throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Renewal order was not found for this tenant.", 404);
            }

            // Golden Rule #1: No silent payments without Finance approval.
            if (order.Status is RenewalOrderStatus.ESTIMATED or RenewalOrderStatus.INSTRUCTED_PAY or RenewalOrderStatus.INSTRUCTED_LAPSE)
            {
                throw new DomainException(
                    "FINANCE_APPROVAL_REQUIRED",
                    $"Cannot authorize card funding for renewal order in status '{order.Status}'. Finance approval is required first.",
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

        var instruction = PaymentInstruction.CreateForCard(
            tenantId,
            instrument.Id,
            request.RenewalOrderId,
            request.InvoiceId,
            request.InvoiceKind,
            direction,
            amount,
            nowUtc);

        var (authKey, authAttempt) = instruction.BeginCardAuthorize(nowUtc);
        await instructionRepository.AddAsync(instruction, ct);

        // Commit AUTHORIZING attempt before external gateway call so IdempotencyKey is durable.
        await unitOfWork.SaveChangesAsync(ct);

        var adapter = railResolver.Resolve(PaymentRail.CREDIT_CARD_API);
        var railRequest = new PaymentRailRequest(
            tenantId,
            instruction.Id,
            instruction.RenewalOrderId,
            instruction.InvoiceId,
            PaymentRail.CREDIT_CARD_API,
            instruction.Direction,
            authKey,
            instruction.Amount,
            instrument.ExternalToken,
            SecCode: null,
            StatementDescriptor: "IP RENEWAL PLATFORM",
            RemittanceReference: (instruction.InvoiceId ?? instruction.RenewalOrderId ?? instruction.Id).ToString("N"));

        try
        {
            var result = await adapter.AuthorizeOrSubmitAsync(railRequest, ct);
            var afterUtc = DateTimeOffset.UtcNow;

            switch (result.Outcome)
            {
                case PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE:
                    instruction.MarkCardAuthorized(
                        authAttempt,
                        result.ExternalTransactionId ?? $"pi_{instruction.Id:N}",
                        result.NetworkAuthOrTraceNumber,
                        result.AuthExpiresAtUtc ?? afterUtc.AddDays(7),
                        afterUtc);

                    if (request.AutoCapture)
                    {
                        var (capKey, capAttempt) = instruction.BeginCardCapture(afterUtc);
                        await unitOfWork.SaveChangesAsync(ct);
                        await ExecuteCaptureInlineAsync(
                            adapter,
                            instruction,
                            capKey,
                            capAttempt,
                            dueDate,
                            ct);
                    }
                    else
                    {
                        await unitOfWork.SaveChangesAsync(ct);
                    }
                    break;

                case PaymentAttemptOutcome.DECLINED_HARD:
                    var hardCode = result.FailureOrReturnCode ?? "card_declined_hard";
                    var hardDetail = result.FailureDetail ?? "Hard card decline; instrument invalidated.";
                    instruction.MarkDeclined(authAttempt, isHardDecline: true, hardCode, hardDetail, afterUtc);
                    instrument.Invalidate($"Hard decline ({hardCode}): {hardDetail}", afterUtc);
                    await unitOfWork.SaveChangesAsync(ct);

                    await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                        tenantId,
                        instruction.RenewalOrderId ?? instruction.Id,
                        PtoTransactionId: null,
                        Channel: PaymentRail.CREDIT_CARD_API.ToString(),
                        Category: "CARD_DECLINE_HARD",
                        DueDate: dueDate,
                        Summary: $"Card hard decline ({hardCode}) — instrument invalidated",
                        Detail: hardDetail), ct);
                    break;

                case PaymentAttemptOutcome.DECLINED_SOFT:
                    var softCode = result.FailureOrReturnCode ?? "insufficient_funds";
                    var softDetail = result.FailureDetail ?? "Soft card decline; controlled retry allowed.";
                    instruction.MarkDeclined(authAttempt, isHardDecline: false, softCode, softDetail, afterUtc);
                    await unitOfWork.SaveChangesAsync(ct);

                    await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                        tenantId,
                        instruction.RenewalOrderId ?? instruction.Id,
                        PtoTransactionId: null,
                        Channel: PaymentRail.CREDIT_CARD_API.ToString(),
                        Category: "CARD_DECLINE_SOFT",
                        DueDate: dueDate,
                        Summary: $"Card soft decline ({softCode}) — review or retry",
                        Detail: softDetail), ct);
                    break;

                default:
                    instruction.MarkAwaitingGatewayConfirmation(authAttempt, result.FailureDetail ?? "Pending gateway confirmation.", afterUtc);
                    await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                        Guid.CreateVersion7(),
                        tenantId,
                        instruction.Id,
                        PaymentRail.CREDIT_CARD_API.ToString(),
                        authKey.Value,
                        afterUtc), ct);
                    await unitOfWork.SaveChangesAsync(ct);
                    break;
            }
        }
        catch (TimeoutException ex)
        {
            // Golden Rule #3: NEVER auto-retry a timeout! Enqueue read-only status inquiry + Ops ticket.
            var timeoutUtc = DateTimeOffset.UtcNow;
            instruction.MarkAwaitingGatewayConfirmation(authAttempt, ex.Message, timeoutUtc);
            await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                Guid.CreateVersion7(),
                tenantId,
                instruction.Id,
                PaymentRail.CREDIT_CARD_API.ToString(),
                authKey.Value,
                timeoutUtc), ct);
            await unitOfWork.SaveChangesAsync(ct);

            await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                tenantId,
                instruction.RenewalOrderId ?? instruction.Id,
                PtoTransactionId: null,
                Channel: PaymentRail.CREDIT_CARD_API.ToString(),
                Category: "PAYMENT_RAIL_TIMEOUT",
                DueDate: dueDate,
                Summary: "Card gateway authorization timed out — zero auto-retry",
                Detail: $"{ex.Message} Read-only inquiry scheduled for idempotency key '{authKey.Value}'."), ct);
        }

        return instruction.ToDto();
    }

    private async Task ExecuteCaptureInlineAsync(
        IPaymentRailAdapter adapter,
        PaymentInstruction instruction,
        Domain.ValueObjects.IdempotencyKey capKey,
        Domain.Entities.PaymentRailAttempt capAttempt,
        DateOnly dueDate,
        CancellationToken ct)
    {
        try
        {
            var capResult = await adapter.CaptureAsync(
                instruction.TenantId,
                instruction.ExternalTransactionId!,
                capKey,
                instruction.Amount,
                ct);
            var nowUtc = DateTimeOffset.UtcNow;

            if (capResult.Outcome == PaymentAttemptOutcome.CAPTURED_PROVISIONAL)
            {
                instruction.MarkCardCaptured(
                    capResult.ExternalTransactionId,
                    capResult.ProcessorFee?.AmountMinorUnits,
                    capResult.NetworkAuthOrTraceNumber,
                    nowUtc);
                await unitOfWork.SaveChangesAsync(ct);
            }
            else
            {
                instruction.MarkAwaitingGatewayConfirmation(capAttempt, capResult.FailureDetail ?? "Awaiting capture confirmation.", nowUtc);
                await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                    Guid.CreateVersion7(),
                    instruction.TenantId,
                    instruction.Id,
                    PaymentRail.CREDIT_CARD_API.ToString(),
                    capKey.Value,
                    nowUtc), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
        }
        catch (TimeoutException ex)
        {
            var nowUtc = DateTimeOffset.UtcNow;
            instruction.MarkAwaitingGatewayConfirmation(capAttempt, ex.Message, nowUtc);
            await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                Guid.CreateVersion7(),
                instruction.TenantId,
                instruction.Id,
                PaymentRail.CREDIT_CARD_API.ToString(),
                capKey.Value,
                nowUtc), ct);
            await unitOfWork.SaveChangesAsync(ct);

            await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                instruction.TenantId,
                instruction.RenewalOrderId ?? instruction.Id,
                PtoTransactionId: null,
                Channel: PaymentRail.CREDIT_CARD_API.ToString(),
                Category: "PAYMENT_RAIL_TIMEOUT",
                DueDate: dueDate,
                Summary: "Card capture timed out — status inquiry scheduled",
                Detail: ex.Message), ct);
        }
    }
}
