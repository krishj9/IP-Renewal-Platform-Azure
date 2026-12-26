using System.Collections.Concurrent;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Infrastructure.RailAdapters;

public sealed class InMemoryMockRailModeStore : IMockRailModeStore
{
    private readonly ConcurrentDictionary<PaymentRail, MockRailMode> _modes = new(
        new Dictionary<PaymentRail, MockRailMode>
        {
            [PaymentRail.CREDIT_CARD_API] = MockRailMode.SUCCESS,
            [PaymentRail.ACH_API] = MockRailMode.SUCCESS_T1
        });

    public MockRailMode GetMode(PaymentRail rail) =>
        _modes.TryGetValue(rail, out var mode)
            ? mode
            : rail == PaymentRail.ACH_API ? MockRailMode.SUCCESS_T1 : MockRailMode.SUCCESS;

    public void SetMode(PaymentRail rail, MockRailMode mode) =>
        _modes[rail] = mode;

    public IReadOnlyDictionary<PaymentRail, MockRailMode> GetAllModes() =>
        new Dictionary<PaymentRail, MockRailMode>(_modes);
}

public sealed class PaymentRailResolver(
    Microsoft.Extensions.Options.IOptions<PaymentGatewayOptions> gatewayOptions,
    MockCardPaymentRailAdapter mockCardAdapter,
    MockAchApiRailAdapter mockAchAdapter,
    HttpCardPaymentRailAdapter httpCardAdapter,
    HttpAchApiRailAdapter httpAchAdapter) : IPaymentRailResolver
{
    private bool UseHttp => string.Equals(gatewayOptions.Value.Mode, "Http", StringComparison.OrdinalIgnoreCase);

    public IPaymentRailAdapter Resolve(PaymentRail rail) => rail switch
    {
        PaymentRail.CREDIT_CARD_API => UseHttp ? httpCardAdapter : mockCardAdapter,
        PaymentRail.ACH_API => UseHttp ? httpAchAdapter : mockAchAdapter,
        _ => throw new DomainException(
            "PAYMENT_RAIL_NOT_IMPLEMENTED",
            $"Payment rail '{rail}' is not implemented in this slice.",
            httpStatusCode: 501)
    };
}

/// <summary>
/// Simulated Credit Card REST API Gateway supporting tokenized Auth/Capture, idempotency replay,
/// SOFT_DECLINE, HARD_DECLINE, TIMEOUT (in-flight hold recoverable via InquireStatusAsync), and CHARGEBACK.
/// </summary>
public sealed class MockCardPaymentRailAdapter(IMockRailModeStore modeStore) : IPaymentRailAdapter
{
    private readonly ConcurrentDictionary<string, PaymentRailResult> _ledger = new(StringComparer.Ordinal);

    public PaymentRail Rail => PaymentRail.CREDIT_CARD_API;

    public Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(request.IdempotencyKey.Value, out var cached))
        {
            return Task.FromResult(cached);
        }

        var mode = modeStore.GetMode(PaymentRail.CREDIT_CARD_API);
        var extId = $"pi_{request.PaymentInstructionId:N}"[..24];
        var authCode = $"{Math.Abs(request.IdempotencyKey.Value.GetHashCode()) % 900000 + 100000}";

        switch (mode)
        {
            case MockRailMode.TIMEOUT:
                // Simulate ambiguous timeout: gateway actually authorized the hold behind a dropped socket.
                // Golden Rule #3 requires read-only InquireStatusAsync rather than re-submitting.
                _ledger[request.IdempotencyKey.Value] = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE,
                    extId,
                    authCode,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: DateTimeOffset.UtcNow.AddDays(7),
                    FailureOrReturnCode: null,
                    FailureDetail: "Recovered authorized hold via read-only gateway status inquiry.");

                throw new TimeoutException(
                    $"Simulated HTTP 504 gateway timeout on CREDIT_CARD_API authorization for '{request.IdempotencyKey.Value}'.");

            case MockRailMode.HARD_DECLINE:
                var hard = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.DECLINED_HARD,
                    ExternalTransactionId: null,
                    NetworkAuthOrTraceNumber: null,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: "stolen_card",
                    FailureDetail: "Simulated hard card decline (stolen_card / pickup_card). Instrument invalidated.");
                _ledger[request.IdempotencyKey.Value] = hard;
                return Task.FromResult(hard);

            case MockRailMode.SOFT_DECLINE:
                var soft = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.DECLINED_SOFT,
                    ExternalTransactionId: null,
                    NetworkAuthOrTraceNumber: null,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: "insufficient_funds",
                    FailureDetail: "Simulated soft card decline (insufficient_funds).");
                _ledger[request.IdempotencyKey.Value] = soft;
                return Task.FromResult(soft);

            default:
                var ok = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE,
                    extId,
                    authCode,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: DateTimeOffset.UtcNow.AddDays(7),
                    FailureOrReturnCode: null,
                    FailureDetail: null);
                _ledger[request.IdempotencyKey.Value] = ok;
                return Task.FromResult(ok);
        }
    }

    public Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(captureIdempotencyKey.Value, out var cached))
        {
            return Task.FromResult(cached);
        }

        // Integer minor-unit interchange fee calculation (2.9% + $0.30 = 30 minor units), zero floating-point.
        var feeMinorUnits = (captureAmount.AmountMinorUnits * 290L / 10_000L) + 30L;
        var fee = Money.FromMinorUnits(feeMinorUnits, captureAmount.Currency);
        var mode = modeStore.GetMode(PaymentRail.CREDIT_CARD_API);

        if (mode == MockRailMode.TIMEOUT)
        {
            _ledger[captureIdempotencyKey.Value] = new PaymentRailResult(
                captureIdempotencyKey,
                PaymentAttemptOutcome.CAPTURED_PROVISIONAL,
                externalTransactionId,
                $"CAP-{externalTransactionId[^6..].ToUpperInvariant()}",
                fee,
                AuthExpiresAtUtc: null,
                FailureOrReturnCode: null,
                FailureDetail: "Recovered captured settlement via read-only inquiry.");

            throw new TimeoutException(
                $"Simulated HTTP 504 timeout on CREDIT_CARD_API capture for '{captureIdempotencyKey.Value}'.");
        }

        var captured = new PaymentRailResult(
            captureIdempotencyKey,
            PaymentAttemptOutcome.CAPTURED_PROVISIONAL,
            externalTransactionId,
            $"CAP-{externalTransactionId[^6..].ToUpperInvariant()}",
            fee,
            AuthExpiresAtUtc: null,
            FailureOrReturnCode: null,
            FailureDetail: null);
        _ledger[captureIdempotencyKey.Value] = captured;
        return Task.FromResult(captured);
    }

    public Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default)
    {
        var voided = new PaymentRailResult(
            voidIdempotencyKey,
            PaymentAttemptOutcome.VOIDED,
            externalTransactionId,
            NetworkAuthOrTraceNumber: null,
            ProcessorFee: null,
            AuthExpiresAtUtc: null,
            FailureOrReturnCode: null,
            FailureDetail: "Authorization voided.");
        _ledger[voidIdempotencyKey.Value] = voided;
        return Task.FromResult(voided);
    }

    public Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(originalIdempotencyKey.Value, out var existing))
        {
            return Task.FromResult(existing);
        }

        return Task.FromResult(new PaymentRailResult(
            originalIdempotencyKey,
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            ExternalTransactionId: null,
            NetworkAuthOrTraceNumber: null,
            ProcessorFee: null,
            AuthExpiresAtUtc: null,
            FailureOrReturnCode: "NOT_FOUND_AT_GATEWAY",
            FailureDetail: "Gateway has no record for this idempotency key."));
    }
}

/// <summary>
/// Simulated Corporate ACH REST API (ODFI) supporting B2B CCD/CTX T+1/T+2 async settlement,
/// TIMEOUT, RETURN_R01, RETURN_R02, RETURN_R29, and NOC_C01.
/// </summary>
public sealed class MockAchApiRailAdapter(IMockRailModeStore modeStore) : IPaymentRailAdapter
{
    private readonly ConcurrentDictionary<string, PaymentRailResult> _ledger = new(StringComparer.Ordinal);
    private int _traceSequence;

    public PaymentRail Rail => PaymentRail.ACH_API;

    public Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(request.IdempotencyKey.Value, out var cached))
        {
            return Task.FromResult(cached);
        }

        var mode = modeStore.GetMode(PaymentRail.ACH_API);
        var seq = Interlocked.Increment(ref _traceSequence);
        var traceNumber = $"02100002{seq:D7}";
        var extId = $"ach_{request.PaymentInstructionId:N}"[..24];

        switch (mode)
        {
            case MockRailMode.TIMEOUT:
                _ledger[request.IdempotencyKey.Value] = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT,
                    extId,
                    traceNumber,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: null,
                    FailureDetail: "Recovered ODFI acceptance via read-only status inquiry.");

                throw new TimeoutException(
                    $"Simulated HTTP 504 timeout on ACH_API submission for '{request.IdempotencyKey.Value}'.");

            case MockRailMode.RETURN_R01:
                var r01 = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.RETURNED,
                    extId,
                    traceNumber,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: "R01",
                    FailureDetail: "Simulated immediate ACH R01 Return — Insufficient Funds.");
                _ledger[request.IdempotencyKey.Value] = r01;
                return Task.FromResult(r01);

            case MockRailMode.RETURN_R02:
                var r02 = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.RETURNED,
                    extId,
                    traceNumber,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: "R02",
                    FailureDetail: "Simulated immediate ACH R02 Return — Account Closed.");
                _ledger[request.IdempotencyKey.Value] = r02;
                return Task.FromResult(r02);

            case MockRailMode.RETURN_R29:
                var r29 = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.RETURNED,
                    extId,
                    traceNumber,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: "R29",
                    FailureDetail: "Simulated ACH R29 Return — Corporate Customer Advises Not Authorized (Debit Filter Block).");
                _ledger[request.IdempotencyKey.Value] = r29;
                return Task.FromResult(r29);

            default:
                // Golden Rule #2: 202 Accepted returns ACCEPTED_PENDING_SETTLEMENT (never FINALIZED!).
                var accepted = new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT,
                    extId,
                    traceNumber,
                    ProcessorFee: null,
                    AuthExpiresAtUtc: null,
                    FailureOrReturnCode: null,
                    FailureDetail: "Accepted by ODFI for T+1/T+2 FedACH clearing window.");
                _ledger[request.IdempotencyKey.Value] = accepted;
                return Task.FromResult(accepted);
        }
    }

    public Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default) =>
        throw new DomainException("ACH_DOES_NOT_SUPPORT_CAPTURE", "ACH transfers settle asynchronously and do not support card Capture.", 400);

    public Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default) =>
        Task.FromResult(new PaymentRailResult(
            voidIdempotencyKey,
            PaymentAttemptOutcome.VOIDED,
            externalTransactionId,
            NetworkAuthOrTraceNumber: null,
            ProcessorFee: null,
            AuthExpiresAtUtc: null,
            FailureOrReturnCode: null,
            FailureDetail: "ACH entry recalled prior to FedACH cutoff."));

    public Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(originalIdempotencyKey.Value, out var existing))
        {
            return Task.FromResult(existing);
        }

        return Task.FromResult(new PaymentRailResult(
            originalIdempotencyKey,
            PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
            ExternalTransactionId: null,
            NetworkAuthOrTraceNumber: null,
            ProcessorFee: null,
            AuthExpiresAtUtc: null,
            FailureOrReturnCode: "NOT_FOUND_AT_ODFI",
            FailureDetail: "ODFI has no record for this idempotency key."));
    }
}
