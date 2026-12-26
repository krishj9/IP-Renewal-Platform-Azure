using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Infrastructure.RailAdapters;

public sealed class PaymentGatewayOptions
{
    public const string SectionName = "PaymentGateway";

    /// <summary>InMemory (default) | Http (calls standalone services/mock-bank-gateway).</summary>
    public string Mode { get; set; } = "InMemory";
    public string BaseUrl { get; set; } = "http://localhost:8090";
    public int TimeoutSeconds { get; set; } = 10;
}

public sealed class HttpCardPaymentRailAdapter(HttpClient httpClient) : IPaymentRailAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PaymentRail Rail => PaymentRail.CREDIT_CARD_API;

    public async Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, "/mock-gw/v1/charges")
            {
                Content = JsonContent.Create(new
                {
                    tenantId = request.TenantId,
                    paymentInstructionId = request.PaymentInstructionId,
                    token = request.InstrumentToken,
                    amountMinorUnits = request.Amount.AmountMinorUnits,
                    currency = request.Amount.Currency,
                    autoCapture = false,
                    statementDescriptor = request.StatementDescriptor,
                    remittanceReference = request.RemittanceReference
                })
            };
            msg.Headers.Add("Idempotency-Key", request.IdempotencyKey.Value);

            using var resp = await httpClient.SendAsync(msg, ct);

            if (resp.StatusCode is HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout or HttpStatusCode.ServiceUnavailable)
            {
                throw new TimeoutException($"Gateway HTTP {(int)resp.StatusCode} timeout on card authorize '{request.IdempotencyKey.Value}'.");
            }

            if (resp.StatusCode == HttpStatusCode.PaymentRequired)
            {
                var declined = await resp.Content.ReadFromJsonAsync<GatewayChargeResponse>(JsonOptions, ct);
                return new PaymentRailResult(
                    request.IdempotencyKey,
                    PaymentAttemptOutcome.DECLINED_SOFT,
                    declined?.ExternalChargeId,
                    null,
                    null,
                    null,
                    declined?.DeclineCode ?? "card_declined",
                    declined?.DeclineDetail ?? "Card declined by payment gateway.");
            }

            resp.EnsureSuccessStatusCode();
            var dto = await resp.Content.ReadFromJsonAsync<GatewayChargeResponse>(JsonOptions, ct)
                ?? throw new InvalidOperationException("Gateway returned empty charge payload.");

            return MapChargeResponse(request.IdempotencyKey, dto, request.Amount.Currency);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"HTTP timeout authorizing card '{request.IdempotencyKey.Value}'.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new TimeoutException($"HTTP transport error authorizing card '{request.IdempotencyKey.Value}': {ex.Message}", ex);
        }
    }

    public async Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default)
    {
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, $"/mock-gw/v1/charges/{Uri.EscapeDataString(externalTransactionId)}/capture")
            {
                Content = JsonContent.Create(new { amountMinorUnits = captureAmount.AmountMinorUnits })
            };
            msg.Headers.Add("Idempotency-Key", captureIdempotencyKey.Value);

            using var resp = await httpClient.SendAsync(msg, ct);
            if (resp.StatusCode is HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout or HttpStatusCode.ServiceUnavailable)
            {
                throw new TimeoutException($"Gateway HTTP {(int)resp.StatusCode} timeout on card capture '{captureIdempotencyKey.Value}'.");
            }

            resp.EnsureSuccessStatusCode();
            var dto = await resp.Content.ReadFromJsonAsync<GatewayChargeResponse>(JsonOptions, ct)
                ?? throw new InvalidOperationException("Gateway returned empty capture payload.");

            return MapChargeResponse(captureIdempotencyKey, dto, captureAmount.Currency);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"HTTP timeout capturing card '{captureIdempotencyKey.Value}'.", ex);
        }
    }

    public async Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default)
    {
        using var resp = await httpClient.PostAsync($"/mock-gw/v1/charges/{Uri.EscapeDataString(externalTransactionId)}/void", null, ct);
        resp.EnsureSuccessStatusCode();
        return new PaymentRailResult(
            voidIdempotencyKey,
            PaymentAttemptOutcome.VOIDED,
            externalTransactionId,
            null,
            null,
            null,
            null,
            "Card authorization voided via gateway.");
    }

    public async Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default)
    {
        using var resp = await httpClient.GetAsync($"/mock-gw/v1/charges?idempotency_key={Uri.EscapeDataString(originalIdempotencyKey.Value)}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return new PaymentRailResult(
                originalIdempotencyKey,
                PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
                null,
                null,
                null,
                null,
                "NOT_FOUND",
                "Read-only gateway inquiry confirmed charge was never created.");
        }

        resp.EnsureSuccessStatusCode();
        var dto = await resp.Content.ReadFromJsonAsync<GatewayChargeResponse>(JsonOptions, ct)
            ?? throw new InvalidOperationException("Gateway returned empty inquiry payload.");

        return MapChargeResponse(originalIdempotencyKey, dto, dto.Currency ?? "USD");
    }

    private static PaymentRailResult MapChargeResponse(IdempotencyKey key, GatewayChargeResponse dto, string currency)
    {
        var outcome = dto.Status switch
        {
            "AUTHORIZED" => PaymentAttemptOutcome.AUTHORIZED_REQUIRES_CAPTURE,
            "CAPTURED" or "REFUNDED" or "PARTIALLY_REFUNDED" => PaymentAttemptOutcome.CAPTURED_PROVISIONAL,
            "VOIDED" => PaymentAttemptOutcome.VOIDED,
            "DECLINED" => PaymentAttemptOutcome.DECLINED_SOFT,
            _ => PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION
        };

        Money? fee = dto.ProcessorFeeMinorUnits > 0
            ? Money.FromMinorUnits(dto.ProcessorFeeMinorUnits, dto.Currency ?? currency)
            : null;

        return new PaymentRailResult(
            key,
            outcome,
            dto.ExternalChargeId,
            dto.NetworkAuthCode,
            fee,
            dto.AuthExpiresAtUtc,
            dto.DeclineCode,
            dto.DeclineDetail);
    }

    private sealed record GatewayChargeResponse(
        string ExternalChargeId,
        string Status,
        string? Currency,
        string? NetworkAuthCode,
        long ProcessorFeeMinorUnits,
        DateTimeOffset? AuthExpiresAtUtc,
        string? DeclineCode,
        string? DeclineDetail);
}

public sealed class HttpAchApiRailAdapter(HttpClient httpClient) : IPaymentRailAdapter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public PaymentRail Rail => PaymentRail.ACH_API;

    public async Task<PaymentRailResult> AuthorizeOrSubmitAsync(
        PaymentRailRequest request,
        CancellationToken ct = default)
    {
        var sec = AchSecCode.Create(request.SecCode).Value;
        try
        {
            using var msg = new HttpRequestMessage(HttpMethod.Post, "/mock-gw/v1/ach/transfers")
            {
                Content = JsonContent.Create(new
                {
                    tenantId = request.TenantId,
                    paymentInstructionId = request.PaymentInstructionId,
                    bankAccountToken = request.InstrumentToken,
                    direction = request.Direction.ToString(),
                    secCode = sec,
                    amountMinorUnits = request.Amount.AmountMinorUnits,
                    currency = request.Amount.Currency,
                    remittanceReference = request.RemittanceReference
                })
            };
            msg.Headers.Add("Idempotency-Key", request.IdempotencyKey.Value);

            using var resp = await httpClient.SendAsync(msg, ct);
            if (resp.StatusCode is HttpStatusCode.GatewayTimeout or HttpStatusCode.RequestTimeout or HttpStatusCode.ServiceUnavailable)
            {
                throw new TimeoutException($"Gateway HTTP {(int)resp.StatusCode} timeout on ACH transfer '{request.IdempotencyKey.Value}'.");
            }

            resp.EnsureSuccessStatusCode();
            var dto = await resp.Content.ReadFromJsonAsync<AchTransferResponse>(JsonOptions, ct)
                ?? throw new InvalidOperationException("Gateway returned empty ACH response.");

            return MapAchResponse(request.IdempotencyKey, dto);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"HTTP timeout submitting ACH '{request.IdempotencyKey.Value}'.", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new TimeoutException($"HTTP transport error submitting ACH '{request.IdempotencyKey.Value}': {ex.Message}", ex);
        }
    }

    public Task<PaymentRailResult> CaptureAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey captureIdempotencyKey,
        Money captureAmount,
        CancellationToken ct = default) =>
        throw new DomainException("ACH_CAPTURE_NOT_SUPPORTED", "ACH transfers settle asynchronously via FedACH windows.", 400);

    public Task<PaymentRailResult> VoidAsync(
        Guid tenantId,
        string externalTransactionId,
        IdempotencyKey voidIdempotencyKey,
        CancellationToken ct = default) =>
        throw new DomainException("ACH_VOID_NOT_SUPPORTED", "Submitted ACH entries cannot be voided via REST.", 400);

    public async Task<PaymentRailResult> InquireStatusAsync(
        IdempotencyKey originalIdempotencyKey,
        CancellationToken ct = default)
    {
        using var resp = await httpClient.GetAsync($"/mock-gw/v1/ach/transfers?idempotency_key={Uri.EscapeDataString(originalIdempotencyKey.Value)}", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return new PaymentRailResult(
                originalIdempotencyKey,
                PaymentAttemptOutcome.AWAITING_GATEWAY_CONFIRMATION,
                null,
                null,
                null,
                null,
                "NOT_FOUND",
                "Read-only gateway inquiry confirmed ACH transfer was never accepted.");
        }

        resp.EnsureSuccessStatusCode();
        var dto = await resp.Content.ReadFromJsonAsync<AchTransferResponse>(JsonOptions, ct)
            ?? throw new InvalidOperationException("Gateway returned empty ACH inquiry payload.");

        return MapAchResponse(originalIdempotencyKey, dto);
    }

    private static PaymentRailResult MapAchResponse(IdempotencyKey key, AchTransferResponse dto)
    {
        var outcome = dto.Status switch
        {
            "SETTLED" => PaymentAttemptOutcome.CAPTURED_PROVISIONAL,
            "RETURNED" => PaymentAttemptOutcome.RETURNED,
            _ => PaymentAttemptOutcome.ACCEPTED_PENDING_SETTLEMENT
        };

        return new PaymentRailResult(
            key,
            outcome,
            dto.ExternalTransferId,
            dto.TraceNumber,
            null,
            null,
            dto.ReturnCode,
            dto.ReturnDetail ?? $"ACH {dto.SecCode} accepted by ODFI (Trace {dto.TraceNumber}).");
    }

    private sealed record AchTransferResponse(
        string ExternalTransferId,
        string Status,
        string SecCode,
        string TraceNumber,
        string? ReturnCode,
        string? ReturnDetail);
}
