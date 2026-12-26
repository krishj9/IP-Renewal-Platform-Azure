using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;

namespace IpPlatform.Modules.Payments.Application.Dtos;

public sealed record PaymentInstrumentDto(
    Guid Id,
    Guid TenantId,
    string InstrumentType,
    string ExternalToken,
    string BrandOrBank,
    string Last4,
    string? RoutingLast4,
    int? ExpMonth,
    int? ExpYear,
    string VerificationStatus,
    int FailedVerifyAttempts,
    bool IsDefault,
    string? StatusReason,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record PaymentRailAttemptDto(
    Guid Id,
    string IdempotencyKey,
    string Phase,
    int AttemptNumber,
    string Outcome,
    long? ProcessorFeeMinorUnits,
    string? NetworkReference,
    string? FailureCode,
    string? FailureDetail,
    DateTimeOffset OccurredAtUtc);

public sealed record PaymentInstructionDto(
    Guid Id,
    Guid TenantId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    string? InvoiceKind,
    Guid InstrumentId,
    string Rail,
    string Direction,
    string? SecCode,
    long AmountMinorUnits,
    string Currency,
    string Status,
    int AttemptCount,
    string? ExternalTransactionId,
    DateTimeOffset? AuthExpiresAtUtc,
    string? ReturnOrDeclineCode,
    string? LastDetail,
    long? DisputeFeeMinorUnits,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<PaymentRailAttemptDto> Attempts);

public sealed record VerifyMicroDepositsResultDto(
    Guid InstrumentId,
    bool Verified,
    string VerificationStatus,
    int FailedVerifyAttempts,
    string? StatusReason);

public sealed record MockRailModeDto(
    string Rail,
    string Mode);

public sealed record WebhookProcessResultDto(
    string Provider,
    string ProviderEventId,
    string EventType,
    bool DuplicateIgnored,
    Guid? PaymentInstructionId,
    string? ResultingStatus,
    Guid? ExceptionTicketId);

public static class PaymentRailMappings
{
    public static PaymentInstrumentDto ToDto(this TenantPaymentInstrument entity) => new(
        entity.Id,
        entity.TenantId,
        entity.InstrumentType.ToString(),
        entity.ExternalToken,
        entity.BrandOrBank,
        entity.Last4,
        entity.RoutingLast4,
        entity.ExpMonth,
        entity.ExpYear,
        entity.VerificationStatus.ToString(),
        entity.FailedVerifyAttempts,
        entity.IsDefault,
        entity.StatusReason,
        entity.CreatedAtUtc,
        entity.UpdatedAtUtc);

    public static PaymentRailAttemptDto ToDto(this PaymentRailAttempt attempt) => new(
        attempt.Id,
        attempt.IdempotencyKey.Value,
        attempt.Phase.ToString(),
        attempt.AttemptNumber,
        attempt.Outcome.ToString(),
        attempt.ProcessorFeeMinorUnits,
        attempt.NetworkReference,
        attempt.FailureCode,
        attempt.FailureDetail,
        attempt.OccurredAtUtc);

    public static PaymentInstructionDto ToDto(this PaymentInstruction entity) => new(
        entity.Id,
        entity.TenantId,
        entity.RenewalOrderId,
        entity.InvoiceId,
        entity.InvoiceKind,
        entity.InstrumentId,
        entity.Rail.ToString(),
        entity.Direction.ToString(),
        entity.SecCode,
        entity.Amount.AmountMinorUnits,
        entity.Amount.Currency,
        entity.Status.ToString(),
        entity.AttemptCount,
        entity.ExternalTransactionId,
        entity.AuthExpiresAtUtc,
        entity.ReturnOrDeclineCode,
        entity.LastDetail,
        entity.DisputeFeeMinorUnits,
        entity.CreatedAtUtc,
        entity.UpdatedAtUtc,
        entity.Attempts.OrderBy(a => a.OccurredAtUtc).Select(a => a.ToDto()).ToList());
}
