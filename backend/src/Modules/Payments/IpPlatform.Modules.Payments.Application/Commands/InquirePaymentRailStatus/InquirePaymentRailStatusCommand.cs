using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.InquirePaymentRailStatus;

/// <summary>
/// Read-only status inquiry triggered after a gateway TimeoutException (Golden Rule #3: zero auto-retry).
/// Reconciles in-flight state if the gateway actually processed the timed-out request.
/// </summary>
public sealed record InquirePaymentRailStatusCommand(
    Guid TenantId,
    Guid PaymentInstructionId,
    string Rail,
    string IdempotencyKey) : IRequest<string>;

public sealed class InquirePaymentRailStatusCommandHandler(
    IPaymentInstructionRepository instructionRepository,
    IPaymentRailResolver railResolver,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<InquirePaymentRailStatusCommand, string>
{
    public async Task<string> Handle(InquirePaymentRailStatusCommand request, CancellationToken ct)
    {
        var instruction = await instructionRepository.GetByIdAsync(request.PaymentInstructionId, request.TenantId, ct);
        if (instruction is null)
        {
            return "NOT_FOUND";
        }

        if (instruction.Status != PaymentInstructionStatus.AWAITING_GATEWAY_CONFIRMATION)
        {
            return instruction.Status.ToString();
        }

        if (!Enum.TryParse<PaymentRail>(request.Rail, ignoreCase: true, out var rail))
        {
            return "INVALID_RAIL";
        }

        var adapter = railResolver.Resolve(rail);
        var inquiry = await adapter.InquireStatusAsync(IdempotencyKey.FromExisting(request.IdempotencyKey), ct);
        var nowUtc = DateTimeOffset.UtcNow;
        var matchingAttempt = instruction.Attempts
            .OrderByDescending(a => a.OccurredAtUtc)
            .FirstOrDefault(a => string.Equals(a.IdempotencyKey.Value, request.IdempotencyKey, StringComparison.Ordinal));

        switch (inquiry.Outcome)
        {
            case PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE when matchingAttempt is not null:
                instruction.MarkCardAuthorized(
                    matchingAttempt,
                    inquiry.ExternalTransactionId ?? $"pi_inq_{instruction.Id:N}",
                    inquiry.NetworkAuthOrTraceNumber,
                    inquiry.AuthExpiresAtUtc ?? nowUtc.AddDays(7),
                    nowUtc);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case PaymentAttemptOutcome.CAPTURED_PROVISIONAL:
                instruction.MarkCardCaptured(
                    inquiry.ExternalTransactionId,
                    inquiry.ProcessorFee?.AmountMinorUnits,
                    inquiry.NetworkAuthOrTraceNumber,
                    nowUtc);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT when matchingAttempt is not null:
                instruction.MarkAchAcceptedByOdfi(
                    matchingAttempt,
                    inquiry.ExternalTransactionId ?? $"ach_inq_{instruction.Id:N}",
                    inquiry.NetworkAuthOrTraceNumber,
                    nowUtc);
                await unitOfWork.SaveChangesAsync(ct);
                break;
        }

        return instruction.Status.ToString();
    }
}
