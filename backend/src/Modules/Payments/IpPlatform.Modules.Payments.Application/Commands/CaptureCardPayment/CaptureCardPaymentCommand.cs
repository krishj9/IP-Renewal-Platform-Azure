using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.CaptureCardPayment;

public sealed record CaptureCardPaymentCommand(Guid PaymentInstructionId) : IRequest<PaymentInstructionDto>;

public sealed class CaptureCardPaymentCommandHandler(
    IRequestContext requestContext,
    IPaymentInstructionRepository instructionRepository,
    IPaymentRailResolver railResolver,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<CaptureCardPaymentCommand, PaymentInstructionDto>
{
    public async Task<PaymentInstructionDto> Handle(CaptureCardPaymentCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.FinanceApprover or Roles.PlatformOps or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Capturing a card payment requires FINANCE_APPROVER or PLATFORM_OPS role.",
                httpStatusCode: 403);
        }

        var instruction = await instructionRepository.GetByIdAsync(request.PaymentInstructionId, tenantId, ct);
        if (instruction is null)
        {
            throw new DomainException("PAYMENT_INSTRUCTION_NOT_FOUND", "Payment instruction was not found for this tenant.", 404);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var (captureKey, captureAttempt) = instruction.BeginCardCapture(nowUtc);
        await unitOfWork.SaveChangesAsync(ct);

        var adapter = railResolver.Resolve(PaymentRail.CREDIT_CARD_API);

        try
        {
            var result = await adapter.CaptureAsync(
                tenantId,
                instruction.ExternalTransactionId!,
                captureKey,
                instruction.Amount,
                ct);
            var afterUtc = DateTimeOffset.UtcNow;

            if (result.Outcome == PaymentAttemptOutcome.CAPTURED_PROVISIONAL)
            {
                instruction.MarkCardCaptured(
                    result.ExternalTransactionId,
                    result.ProcessorFee?.AmountMinorUnits,
                    result.NetworkAuthOrTraceNumber,
                    afterUtc);
                await unitOfWork.SaveChangesAsync(ct);
            }
            else if (result.Outcome is PaymentAttemptOutcome.DECLINED_HARD or PaymentAttemptOutcome.DECLINED_SOFT)
            {
                instruction.MarkDeclined(
                    captureAttempt,
                    result.Outcome == PaymentAttemptOutcome.DECLINED_HARD,
                    result.FailureOrReturnCode ?? "capture_declined",
                    result.FailureDetail ?? "Capture rejected by issuer.",
                    afterUtc);
                await unitOfWork.SaveChangesAsync(ct);
            }
            else
            {
                instruction.MarkAwaitingGatewayConfirmation(captureAttempt, result.FailureDetail ?? "Awaiting capture settlement.", afterUtc);
                await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                    Guid.CreateVersion7(),
                    tenantId,
                    instruction.Id,
                    PaymentRail.CREDIT_CARD_API.ToString(),
                    captureKey.Value,
                    afterUtc), ct);
                await unitOfWork.SaveChangesAsync(ct);
            }
        }
        catch (TimeoutException ex)
        {
            var timeoutUtc = DateTimeOffset.UtcNow;
            instruction.MarkAwaitingGatewayConfirmation(captureAttempt, ex.Message, timeoutUtc);
            await unitOfWork.EnqueueAsync(new CheckPaymentRailStatusIntegrationEvent(
                Guid.CreateVersion7(),
                tenantId,
                instruction.Id,
                PaymentRail.CREDIT_CARD_API.ToString(),
                captureKey.Value,
                timeoutUtc), ct);
            await unitOfWork.SaveChangesAsync(ct);

            await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                tenantId,
                instruction.RenewalOrderId ?? instruction.Id,
                PtoTransactionId: null,
                Channel: PaymentRail.CREDIT_CARD_API.ToString(),
                Category: "PAYMENT_RAIL_TIMEOUT",
                DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(7)),
                Summary: "Card capture timed out — zero auto-retry",
                Detail: ex.Message), ct);
        }

        return instruction.ToDto();
    }
}
