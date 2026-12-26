using System.Text.Json;
using MockBank.Application.Dtos;
using MockBank.Application.Ports;
using MockBank.Domain;
using MockBank.Domain.Entities;

namespace MockBank.Application.Services;

public sealed class MockBankGatewayService(
    IMockBankStore store,
    IPlatformWebhookClient webhookClient,
    TimeProvider timeProvider)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<VaultTokenDto> CreateTokenAsync(
        CreateTokenRequest request,
        string? mockBehaviorHeader,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var (behavior, _, timeoutDelayMs) = await ResolveBehaviorAsync("CARD", mockBehaviorHeader, ct);
        await ApplyTimeoutIfConfiguredAsync(behavior, timeoutDelayMs, ct);

        var type = request.InstrumentType?.Trim().ToUpperInvariant() ?? "CARD";
        VaultToken created;

        if (type == "CARD")
        {
            // Accept optional ephemeral cardNumber solely to derive last4; NEVER store or log raw PAN.
            var derivedLast4 = !string.IsNullOrWhiteSpace(request.CardNumber)
                ? new string(request.CardNumber.Where(char.IsAsciiDigit).ToArray()) is { Length: >= 4 } digits
                    ? digits[^4..]
                    : throw new MockBankException("INVALID_CARD_NUMBER", "Mock card number must contain at least 4 digits.")
                : request.Last4 ?? "4242";

            created = VaultToken.CreateCard(
                request.BrandOrBank ?? "VISA",
                derivedLast4,
                request.ExpMonth ?? 12,
                request.ExpYear ?? nowUtc.Year + 3,
                nowUtc);
        }
        else if (type == "BANK_ACH")
        {
            created = VaultToken.CreateBankAch(
                request.BrandOrBank ?? "Mock Commercial Bank",
                request.Last4 ?? "6789",
                request.RoutingNumber9Digits ?? "021000021",
                request.InstantVerified,
                nowUtc);
        }
        else
        {
            throw new MockBankException("INVALID_INSTRUMENT_TYPE", $"Unsupported instrumentType '{request.InstrumentType}'. Use CARD or BANK_ACH.");
        }

        await store.AddTokenAsync(created, ct);
        await store.SaveChangesAsync(ct);
        return created.ToDto();
    }

    public async Task<GatewayChargeDto> CreateChargeAsync(
        string idempotencyKey,
        CreateChargeRequest request,
        string? mockBehaviorHeader,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var existing = await store.FindChargeByIdempotencyKeyAsync(idempotencyKey.Trim(), ct);
        if (existing is not null)
        {
            existing.EnsureIdempotentMatch(request.Token, request.AmountMinorUnits, request.Currency);
            return existing.ToDto();
        }

        var (behavior, feeVariance, timeoutDelayMs) = await ResolveBehaviorAsync("CARD", mockBehaviorHeader, ct);
        var money = MinorUnitMoney.Positive(request.AmountMinorUnits, request.Currency);

        var charge = GatewayCharge.Authorize(
            idempotencyKey,
            request.TenantId,
            request.PaymentInstructionId,
            request.Token,
            money,
            request.StatementDescriptor ?? "IP RENEWAL PLATFORM",
            request.RemittanceReference ?? idempotencyKey,
            behavior,
            nowUtc);

        if (charge.Status == "AUTHORIZED" && request.AutoCapture)
        {
            var varianceDelta = behavior == MockBehaviorMode.FEE_VARIANCE ? feeVariance : 0L;
            charge.Capture(request.AmountMinorUnits, varianceDelta, nowUtc);
        }

        await store.AddChargeAsync(charge, ct);

        if (charge.Status == "DECLINED")
        {
            await EnqueueWebhookAsync(
                provider: "card",
                eventType: "payment.failed",
                idempotencyKey: charge.IdempotencyKey,
                externalId: charge.ExternalChargeId,
                processorFeeMinorUnits: null,
                networkRef: null,
                returnOrDisputeCode: charge.DeclineCode,
                disputeFeeMinorUnits: null,
                detail: charge.DeclineDetail,
                nowUtc,
                ct);
        }
        else if (charge.Status == "CAPTURED")
        {
            await EnqueueWebhookAsync(
                provider: "card",
                eventType: "payment.settled",
                idempotencyKey: charge.IdempotencyKey,
                externalId: charge.ExternalChargeId,
                processorFeeMinorUnits: charge.ProcessorFeeMinorUnits,
                networkRef: charge.NetworkAuthCode,
                returnOrDisputeCode: null,
                disputeFeeMinorUnits: null,
                detail: "Card charge authorized and captured.",
                nowUtc,
                ct);
        }

        await store.SaveChangesAsync(ct);

        // Golden Rule #3 simulation: persist authorized hold, then simulate HTTP 504 gateway timeout
        // so the platform recovers cleanly via read-only GET /mock-gw/v1/charges?idempotency_key=...
        if (behavior == MockBehaviorMode.TIMEOUT)
        {
            if (timeoutDelayMs > 0)
            {
                await Task.Delay(timeoutDelayMs, ct);
            }

            throw new MockBankException(
                "GATEWAY_TIMEOUT",
                $"Simulated gateway timeout for charge '{charge.IdempotencyKey}'. Use read-only status inquiry before retrying.",
                httpStatusCode: 504);
        }

        return charge.ToDto();
    }

    public async Task<GatewayChargeDto> CaptureChargeAsync(
        string externalChargeId,
        string idempotencyKey,
        CaptureChargeRequest? request,
        string? mockBehaviorHeader,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var charge = await store.FindChargeByExternalIdAsync(externalChargeId.Trim(), ct)
            ?? throw new MockBankException("CHARGE_NOT_FOUND", $"Charge '{externalChargeId}' was not found.", 404);

        var (behavior, feeVariance, timeoutDelayMs) = await ResolveBehaviorAsync("CARD", mockBehaviorHeader, ct);
        var wasAlreadyCaptured = charge.Status == "CAPTURED";
        var varianceDelta = behavior == MockBehaviorMode.FEE_VARIANCE ? feeVariance : 0L;

        charge.Capture(request?.AmountMinorUnits, varianceDelta, nowUtc);

        if (!wasAlreadyCaptured)
        {
            await EnqueueWebhookAsync(
                provider: "card",
                eventType: "payment.settled",
                idempotencyKey: string.IsNullOrWhiteSpace(idempotencyKey) ? charge.IdempotencyKey : idempotencyKey.Trim(),
                externalId: charge.ExternalChargeId,
                processorFeeMinorUnits: charge.ProcessorFeeMinorUnits,
                networkRef: $"CAP-{charge.ExternalChargeId[^6..].ToUpperInvariant()}",
                returnOrDisputeCode: null,
                disputeFeeMinorUnits: null,
                detail: $"Captured {charge.CapturedAmountMinorUnits} {charge.Currency} (fee {charge.ProcessorFeeMinorUnits}).",
                nowUtc,
                ct);
        }

        await store.SaveChangesAsync(ct);

        if (behavior == MockBehaviorMode.TIMEOUT)
        {
            if (timeoutDelayMs > 0)
            {
                await Task.Delay(timeoutDelayMs, ct);
            }

            throw new MockBankException("GATEWAY_TIMEOUT", "Simulated gateway timeout during capture.", 504);
        }

        return charge.ToDto();
    }

    public async Task<GatewayChargeDto> RefundChargeAsync(
        string externalChargeId,
        RefundChargeRequest request,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var charge = await store.FindChargeByExternalIdAsync(externalChargeId.Trim(), ct)
            ?? throw new MockBankException("CHARGE_NOT_FOUND", $"Charge '{externalChargeId}' was not found.", 404);

        charge.Refund(request.AmountMinorUnits, nowUtc);
        await store.SaveChangesAsync(ct);
        return charge.ToDto();
    }

    public async Task<GatewayChargeDto> VoidChargeAsync(string externalChargeId, CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var charge = await store.FindChargeByExternalIdAsync(externalChargeId.Trim(), ct)
            ?? throw new MockBankException("CHARGE_NOT_FOUND", $"Charge '{externalChargeId}' was not found.", 404);

        charge.Void(nowUtc);
        await store.SaveChangesAsync(ct);
        return charge.ToDto();
    }

    public async Task<GatewayChargeDto?> InquireChargeAsync(string idempotencyKey, CancellationToken ct = default)
    {
        var charge = await store.FindChargeByIdempotencyKeyAsync(idempotencyKey.Trim(), ct);
        return charge?.ToDto();
    }

    public async Task<VerifyBankAccountResponse> VerifyBankAccountAsync(
        VerifyBankAccountRequest request,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();

        if (!string.IsNullOrWhiteSpace(request.Token))
        {
            var token = await store.FindTokenAsync(request.Token.Trim(), ct)
                ?? throw new MockBankException("TOKEN_NOT_FOUND", $"Bank token '{request.Token}' was not found.", 404);

            if (request.MicroDepositAmountA.HasValue && request.MicroDepositAmountB.HasValue)
            {
                var verified = token.VerifyMicroDeposits(request.MicroDepositAmountA.Value, request.MicroDepositAmountB.Value, nowUtc);
                await store.SaveChangesAsync(ct);
                return new VerifyBankAccountResponse(
                    token.Token,
                    verified,
                    token.VerificationStatus,
                    token.FailedVerifyAttempts,
                    verified ? "Micro-deposits matched." : "Amounts did not match test micro-deposits.");
            }

            return new VerifyBankAccountResponse(
                token.Token,
                token.VerificationStatus == "VERIFIED",
                token.VerificationStatus,
                token.FailedVerifyAttempts,
                token.VerificationStatus == "MICRO_DEPOSITS_SENT" ? "Dev micro-deposits: 32 and 45 minor units." : null);
        }

        var created = VaultToken.CreateBankAch(
            request.BankName ?? "Mock Commercial Bank",
            request.Last4 ?? "6789",
            request.RoutingNumber9Digits ?? "021000021",
            request.InstantVerified,
            nowUtc);

        await store.AddTokenAsync(created, ct);
        await store.SaveChangesAsync(ct);

        return new VerifyBankAccountResponse(
            created.Token,
            created.VerificationStatus == "VERIFIED",
            created.VerificationStatus,
            created.FailedVerifyAttempts,
            created.VerificationStatus == "MICRO_DEPOSITS_SENT" ? "Dev micro-deposits sent: 32 and 45 minor units." : "Instant open-banking verified.");
    }

    public async Task<AchTransferDto> SubmitAchTransferAsync(
        string idempotencyKey,
        SubmitAchTransferRequest request,
        string? mockBehaviorHeader,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var existing = await store.FindAchByIdempotencyKeyAsync(idempotencyKey.Trim(), ct);
        if (existing is not null)
        {
            existing.EnsureIdempotentMatch(request.BankAccountToken, request.AmountMinorUnits, request.SecCode);
            return existing.ToDto();
        }

        var (behavior, _, timeoutDelayMs) = await ResolveBehaviorAsync("ACH", mockBehaviorHeader, ct);
        var money = MinorUnitMoney.Positive(request.AmountMinorUnits, request.Currency);

        var transfer = AchTransfer.Submit(
            idempotencyKey,
            request.TenantId,
            request.PaymentInstructionId,
            request.BankAccountToken,
            request.Direction,
            request.SecCode,
            money,
            request.RemittanceReference ?? idempotencyKey,
            behavior,
            nowUtc,
            request.SettlementDelaySeconds ?? 15);

        await store.AddAchTransferAsync(transfer, ct);
        await store.SaveChangesAsync(ct);

        if (behavior == MockBehaviorMode.TIMEOUT)
        {
            if (timeoutDelayMs > 0)
            {
                await Task.Delay(timeoutDelayMs, ct);
            }

            throw new MockBankException(
                "GATEWAY_TIMEOUT",
                $"Simulated gateway timeout for ACH transfer '{transfer.IdempotencyKey}'. Use read-only inquiry.",
                httpStatusCode: 504);
        }

        return transfer.ToDto();
    }

    public async Task<AchTransferDto?> InquireAchTransferAsync(string idempotencyKey, CancellationToken ct = default)
    {
        var transfer = await store.FindAchByIdempotencyKeyAsync(idempotencyKey.Trim(), ct);
        return transfer?.ToDto();
    }

    public async Task<TriggerSettlementResult> TriggerAchSettlementAsync(
        TriggerSettlementRequest request,
        bool onlyDueByClock,
        CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        IReadOnlyList<AchTransfer> targets;

        if (!string.IsNullOrWhiteSpace(request.ExternalTransferId))
        {
            var single = await store.FindAchByExternalIdAsync(request.ExternalTransferId.Trim(), ct)
                ?? throw new MockBankException("ACH_TRANSFER_NOT_FOUND", $"ACH transfer '{request.ExternalTransferId}' was not found.", 404);
            targets = [single];
        }
        else
        {
            targets = await store.ListPendingAchTransfersAsync(onlyDueByClock ? nowUtc : null, ct);
        }

        var settledCount = 0;
        var returnedCount = 0;
        var updatedDtos = new List<AchTransferDto>(targets.Count);

        foreach (var tx in targets)
        {
            if (tx.Status != "ACCEPTED_BY_ODFI")
            {
                updatedDtos.Add(tx.ToDto());
                continue;
            }

            var returnCode = request.ForceReturnCode;
            if (string.IsNullOrWhiteSpace(returnCode) &&
                string.Equals(tx.BehaviorApplied, nameof(MockBehaviorMode.ACH_R01_NSF), StringComparison.OrdinalIgnoreCase))
            {
                returnCode = "R01";
            }

            if (!string.IsNullOrWhiteSpace(returnCode))
            {
                var cleanCode = returnCode.Trim().ToUpperInvariant();
                var detail = cleanCode switch
                {
                    "R01" => "R01: Insufficient Funds (simulated RDFI return).",
                    "R02" => "R02: Account Closed (simulated RDFI return).",
                    "R29" => "R29: Corporate Customer Advises Not Authorized (debit filter block).",
                    _ => $"{cleanCode}: Simulated ACH return."
                };

                tx.MarkReturned(cleanCode, detail, nowUtc);
                returnedCount++;

                await EnqueueWebhookAsync(
                    provider: "ach",
                    eventType: "ach.returned",
                    idempotencyKey: tx.IdempotencyKey,
                    externalId: tx.ExternalTransferId,
                    processorFeeMinorUnits: null,
                    networkRef: tx.TraceNumber,
                    returnOrDisputeCode: cleanCode,
                    disputeFeeMinorUnits: null,
                    detail: detail,
                    nowUtc,
                    ct);
            }
            else
            {
                tx.MarkSettled(nowUtc);
                settledCount++;

                await EnqueueWebhookAsync(
                    provider: "ach",
                    eventType: "payment.settled",
                    idempotencyKey: tx.IdempotencyKey,
                    externalId: tx.ExternalTransferId,
                    processorFeeMinorUnits: 0L,
                    networkRef: tx.TraceNumber,
                    returnOrDisputeCode: null,
                    disputeFeeMinorUnits: null,
                    detail: $"ACH {tx.SecCode} settled asynchronously (Trace {tx.TraceNumber}).",
                    nowUtc,
                    ct);
            }

            updatedDtos.Add(tx.ToDto());
        }

        if (settledCount > 0 || returnedCount > 0)
        {
            await store.SaveChangesAsync(ct);
        }

        var webhooksDispatched = request.DeliverWebhooksImmediately
            ? await DispatchDueWebhooksAsync(ct)
            : 0;

        return new TriggerSettlementResult(settledCount, returnedCount, webhooksDispatched, updatedDtos);
    }

    public async Task<int> DispatchDueWebhooksAsync(CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var pending = await store.ListDueWebhookDeliveriesAsync(nowUtc, maxCount: 25, ct);
        if (pending.Count == 0)
        {
            return 0;
        }

        var deliveredCount = 0;
        foreach (var delivery in pending)
        {
            var resp = await webhookClient.PostSignedWebhookAsync(delivery.TargetPath, delivery.PayloadJson, ct);
            if (resp.Succeeded)
            {
                delivery.MarkDelivered(resp.StatusCode ?? 200, timeProvider.GetUtcNow());
                deliveredCount++;
            }
            else
            {
                delivery.MarkAttemptFailed(resp.StatusCode, resp.ErrorDetail ?? "Webhook delivery failed.", timeProvider.GetUtcNow());
            }
        }

        await store.SaveChangesAsync(ct);
        return deliveredCount;
    }

    public async Task<SimulationModeDto> SetSimulationModeAsync(SetSimulationModeRequest request, CancellationToken ct = default)
    {
        var nowUtc = timeProvider.GetUtcNow();
        var scope = string.IsNullOrWhiteSpace(request.Scope) ? "DEFAULT" : request.Scope.Trim().ToUpperInvariant();
        var mode = BankingValidators.ParseBehaviorOrDefault(request.Mode, MockBehaviorMode.SUCCESS);

        var existing = await store.GetSimulationSettingAsync(scope, ct);
        if (existing is null)
        {
            existing = SimulationSetting.Create(scope, mode, request.FeeVarianceMinorUnits, request.TimeoutDelayMs, nowUtc);
            await store.UpsertSimulationSettingAsync(existing, ct);
        }
        else
        {
            existing.Update(mode, request.FeeVarianceMinorUnits, request.TimeoutDelayMs, nowUtc);
        }

        await store.SaveChangesAsync(ct);
        return existing.ToDto();
    }

    public async Task<IReadOnlyList<SimulationModeDto>> ListSimulationModesAsync(CancellationToken ct = default)
    {
        var settings = await store.ListSimulationSettingsAsync(ct);
        return settings.Select(s => s.ToDto()).ToList();
    }

    public async Task<(MockBehaviorMode Mode, long FeeVarianceMinorUnits, int TimeoutDelayMs)> ResolveBehaviorAsync(
        string scope,
        string? headerValue,
        CancellationToken ct = default)
    {
        var scoped = await store.GetSimulationSettingAsync(scope, ct)
            ?? await store.GetSimulationSettingAsync("DEFAULT", ct);

        var fallbackMode = scoped is not null
            ? BankingValidators.ParseBehaviorOrDefault(scoped.Mode, MockBehaviorMode.SUCCESS)
            : MockBehaviorMode.SUCCESS;

        var mode = BankingValidators.ParseBehaviorOrDefault(headerValue, fallbackMode);
        var feeVariance = scoped?.FeeVarianceMinorUnits > 0 ? scoped.FeeVarianceMinorUnits : 1_000L;
        var timeoutDelayMs = scoped?.TimeoutDelayMs ?? 0;

        return (mode, feeVariance, timeoutDelayMs);
    }

    private async Task EnqueueWebhookAsync(
        string provider,
        string eventType,
        string idempotencyKey,
        string? externalId,
        long? processorFeeMinorUnits,
        string? networkRef,
        string? returnOrDisputeCode,
        long? disputeFeeMinorUnits,
        string? detail,
        DateTimeOffset nowUtc,
        CancellationToken ct)
    {
        var eventId = $"evt_gw_{Guid.CreateVersion7():N}";
        var payload = new Dictionary<string, object?>
        {
            ["event_id"] = eventId,
            ["event_type"] = eventType,
            ["idempotency_key"] = idempotencyKey,
            ["external_transaction_id"] = externalId,
            ["processor_fee_minor_units"] = processorFeeMinorUnits,
            ["network_reference"] = networkRef,
            ["return_or_dispute_code"] = returnOrDisputeCode,
            ["dispute_fee_minor_units"] = disputeFeeMinorUnits,
            ["detail"] = detail
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions);
        var delivery = OutboundWebhookDelivery.Create(eventId, provider, eventType, json, nowUtc);
        await store.AddWebhookDeliveryAsync(delivery, ct);
    }

    private static async Task ApplyTimeoutIfConfiguredAsync(MockBehaviorMode behavior, int timeoutDelayMs, CancellationToken ct)
    {
        if (behavior == MockBehaviorMode.TIMEOUT)
        {
            if (timeoutDelayMs > 0)
            {
                await Task.Delay(timeoutDelayMs, ct);
            }

            throw new MockBankException("GATEWAY_TIMEOUT", "Simulated HTTP 504 gateway timeout.", 504);
        }
    }
}
