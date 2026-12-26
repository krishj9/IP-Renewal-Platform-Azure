using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Entities;

public sealed class PaymentRailAttempt : Entity<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid PaymentInstructionId { get; private set; }
    public IdempotencyKey IdempotencyKey { get; private set; } = IdempotencyKey.FromExisting("placeholder:1");
    public PaymentAttemptPhase Phase { get; private set; }
    public int AttemptNumber { get; private set; }
    public PaymentAttemptOutcome Outcome { get; private set; }
    public long? ProcessorFeeMinorUnits { get; private set; }
    public string? NetworkReference { get; private set; }
    public string? FailureCode { get; private set; }
    public string? FailureDetail { get; private set; }
    public DateTimeOffset OccurredAtUtc { get; private set; }

    private PaymentRailAttempt()
    {
    }

    private PaymentRailAttempt(
        Guid id,
        Guid tenantId,
        Guid paymentInstructionId,
        IdempotencyKey idempotencyKey,
        PaymentAttemptPhase phase,
        int attemptNumber,
        PaymentAttemptOutcome outcome,
        long? processorFeeMinorUnits,
        string? networkReference,
        string? failureCode,
        string? failureDetail,
        DateTimeOffset occurredAtUtc) : base(id)
    {
        TenantId = tenantId;
        PaymentInstructionId = paymentInstructionId;
        IdempotencyKey = idempotencyKey;
        Phase = phase;
        AttemptNumber = attemptNumber;
        Outcome = outcome;
        ProcessorFeeMinorUnits = processorFeeMinorUnits;
        NetworkReference = networkReference;
        FailureCode = failureCode;
        FailureDetail = failureDetail;
        OccurredAtUtc = occurredAtUtc;
    }

    public static PaymentRailAttempt Create(
        Guid tenantId,
        Guid paymentInstructionId,
        IdempotencyKey idempotencyKey,
        PaymentAttemptPhase phase,
        int attemptNumber,
        PaymentAttemptOutcome outcome,
        long? processorFeeMinorUnits,
        string? networkReference,
        string? failureCode,
        string? failureDetail,
        DateTimeOffset occurredAtUtc)
    {
        if (tenantId == Guid.Empty || paymentInstructionId == Guid.Empty)
        {
            throw new DomainException("INVALID_RAIL_ATTEMPT", "TenantId and PaymentInstructionId are required.");
        }

        if (attemptNumber <= 0)
        {
            throw new DomainException("INVALID_ATTEMPT_NUMBER", "Attempt number must be positive.");
        }

        return new PaymentRailAttempt(
            Guid.CreateVersion7(),
            tenantId,
            paymentInstructionId,
            idempotencyKey,
            phase,
            attemptNumber,
            outcome,
            processorFeeMinorUnits,
            networkReference,
            failureCode,
            failureDetail,
            occurredAtUtc);
    }

    public void UpdateOutcome(
        PaymentAttemptOutcome outcome,
        long? processorFeeMinorUnits,
        string? networkReference,
        string? failureCode,
        string? failureDetail)
    {
        Outcome = outcome;
        if (processorFeeMinorUnits.HasValue)
        {
            ProcessorFeeMinorUnits = processorFeeMinorUnits;
        }

        if (!string.IsNullOrWhiteSpace(networkReference))
        {
            NetworkReference = networkReference;
        }

        FailureCode = failureCode;
        FailureDetail = failureDetail;
    }
}
