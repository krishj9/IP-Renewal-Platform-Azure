using IpPlatform.BuildingBlocks.Domain;

namespace IpPlatform.Modules.Payments.Domain.ValueObjects;

public sealed record IdempotencyKey
{
    public string Value { get; }

    private IdempotencyKey()
    {
        Value = string.Empty;
    }

    private IdempotencyKey(string value)
    {
        Value = value;
    }

    public static IdempotencyKey Create(Guid renewalOrderId, int attemptNumber)
    {
        if (renewalOrderId == Guid.Empty)
        {
            throw new DomainException("INVALID_RENEWAL_ORDER_ID", "Renewal order ID is required for idempotency key.");
        }

        if (attemptNumber <= 0)
        {
            throw new DomainException("INVALID_ATTEMPT_NUMBER", "Attempt number must be positive.");
        }

        return new IdempotencyKey($"{renewalOrderId:N}:{attemptNumber}");
    }

    public static IdempotencyKey CreateForPhase(Guid instructionId, string phase, int attemptNumber)
    {
        if (instructionId == Guid.Empty)
        {
            throw new DomainException("INVALID_INSTRUCTION_ID", "Payment instruction ID is required for idempotency key.");
        }

        if (string.IsNullOrWhiteSpace(phase) || phase.Trim().Length > 16)
        {
            throw new DomainException("INVALID_IDEMPOTENCY_PHASE", "Idempotency phase must be 1 to 16 characters.");
        }

        if (attemptNumber <= 0)
        {
            throw new DomainException("INVALID_ATTEMPT_NUMBER", "Attempt number must be positive.");
        }

        var normalizedPhase = phase.Trim().ToUpperInvariant();
        return new IdempotencyKey($"{instructionId:N}:{normalizedPhase}:{attemptNumber}");
    }

    public static IdempotencyKey FromExisting(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 64)
        {
            throw new DomainException("INVALID_IDEMPOTENCY_KEY", "Idempotency key is invalid.");
        }

        return new IdempotencyKey(raw.Trim());
    }

    public override string ToString() => Value;
}
