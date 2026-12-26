using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Application.Ports;

public sealed record PaymentRailRequest(
    Guid TenantId,
    Guid PaymentInstructionId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    PaymentRail Rail,
    PaymentDirection Direction,
    IdempotencyKey IdempotencyKey,
    Money Amount,
    string InstrumentToken,
    string? SecCode,
    string StatementDescriptor,
    string RemittanceReference);

public sealed record PaymentRailResult(
    IdempotencyKey IdempotencyKey,
    PaymentAttemptOutcome Outcome,
    string? ExternalTransactionId,
    string? NetworkAuthOrTraceNumber,
    Money? ProcessorFee,
    DateTimeOffset? AuthExpiresAtUtc,
    string? FailureOrReturnCode,
    string? FailureDetail);

public interface IPaymentRailAdapter
{
    PaymentRail Rail { get; }

    Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default);

    Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default);

    Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default);

    Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default);
}

public interface IPaymentRailResolver
{
    IPaymentRailAdapter Resolve(PaymentRail rail);
}

public interface IMockRailModeStore
{
    MockRailMode GetMode(PaymentRail rail);
    void SetMode(PaymentRail rail, MockRailMode mode);
    IReadOnlyDictionary<PaymentRail, MockRailMode> GetAllModes();
}

public interface IWebhookSignatureVerifier
{
    bool VerifyHmacSha256(
        string provider,
        long unixTimestampSeconds,
        ReadOnlySpan<byte> rawPayloadUtf8,
        string signatureHeaderValue,
        DateTimeOffset nowUtc);

    string ComputeTestSignature(string provider, long unixTimestampSeconds, ReadOnlySpan<byte> rawPayloadUtf8);
}

public interface ITenantPaymentInstrumentRepository : IRepository<TenantPaymentInstrument, Guid>
{
    Task<IReadOnlyList<TenantPaymentInstrument>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<TenantPaymentInstrument?> GetDefaultByTypeAsync(Guid tenantId, PaymentInstrumentType type, CancellationToken ct = default);
}

public interface IPaymentInstructionRepository : IRepository<PaymentInstruction, Guid>
{
    Task<IReadOnlyList<PaymentInstruction>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<PaymentInstruction?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<PaymentInstruction?> GetByExternalTransactionIdAsync(string externalTransactionId, CancellationToken ct = default);
}

public interface IInboundWebhookInboxStore
{
    Task<bool> ExistsAsync(string provider, string providerEventId, CancellationToken ct = default);

    /// <summary>
    /// Stages a unique (provider, providerEventId) webhook delivery into the current Payments Unit of Work
    /// so inbox deduplication, state updates, Outbox messages, and ops.audit_entries commit atomically.
    /// </summary>
    Task StageAsync(
        string provider,
        string providerEventId,
        string eventType,
        string payloadSha256,
        string payloadJson,
        DateTimeOffset receivedAtUtc,
        CancellationToken ct = default);
}
