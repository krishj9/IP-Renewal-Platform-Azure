using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.AuthorizeCardPayment;
using IpPlatform.Modules.Payments.Application.Commands.CaptureCardPayment;
using IpPlatform.Modules.Payments.Application.Commands.InitiateAchTransfer;
using IpPlatform.Modules.Payments.Application.Commands.ProcessPaymentWebhook;
using IpPlatform.Modules.Payments.Application.Commands.RegisterPaymentInstrument;
using IpPlatform.Modules.Payments.Application.Commands.VerifyMicroDeposits;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Application.Queries.ListPaymentInstruments;
using IpPlatform.Modules.Payments.Application.Queries.ListPaymentInstructions;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class PaymentRailEndpoints
{
    public const string WebhookTimestampHeader = "X-Gateway-Timestamp";
    public const string WebhookSignatureHeader = "X-Gateway-Signature";

    private static readonly JsonSerializerOptions WebhookJsonOptions = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapPaymentRailEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/payment-instruments", async (
            [FromBody] RegisterPaymentInstrumentRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new RegisterPaymentInstrumentCommand(
                request.InstrumentType,
                request.ExternalToken,
                request.BrandOrBank,
                request.Last4,
                request.RoutingNumber9Digits,
                request.ExpMonth,
                request.ExpYear,
                request.InstantVerified,
                request.IsDefault), ct);

            return Results.Created($"/api/v1/payment-instruments/{result.Id}", result);
        })
        .WithName("RegisterPaymentInstrument")
        .Produces<PaymentInstrumentDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/payment-instruments", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListPaymentInstrumentsQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListPaymentInstruments")
        .Produces<IReadOnlyList<PaymentInstrumentDto>>(StatusCodes.Status200OK);

        group.MapPost("/payment-instruments/{id:guid}/verify-microdeposits", async (
            Guid id,
            [FromBody] VerifyMicroDepositsRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new VerifyMicroDepositsCommand(
                id,
                request.AmountAMinorUnits,
                request.AmountBMinorUnits), ct);

            return Results.Ok(result);
        })
        .WithName("VerifyMicroDeposits")
        .Produces<VerifyMicroDepositsResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/payments/instructions", async (
            [FromBody] CreatePaymentInstructionRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            if (!Enum.TryParse<PaymentRail>(request.Rail?.Trim(), ignoreCase: true, out var parsedRail))
            {
                throw new DomainException(
                    "INVALID_PAYMENT_RAIL",
                    $"Invalid payment rail '{request.Rail}'. Allowed: CREDIT_CARD_API, ACH_API.",
                    httpStatusCode: 400);
            }

            PaymentInstructionDto result = parsedRail switch
            {
                PaymentRail.CREDIT_CARD_API => await sender.Send(new AuthorizeCardPaymentCommand(
                    request.InstrumentId,
                    request.RenewalOrderId,
                    request.InvoiceId,
                    request.InvoiceKind,
                    request.AmountMinorUnits,
                    request.Currency,
                    request.Direction,
                    request.AutoCapture), ct),

                PaymentRail.ACH_API => await sender.Send(new InitiateAchTransferCommand(
                    request.InstrumentId,
                    request.RenewalOrderId,
                    request.InvoiceId,
                    request.InvoiceKind,
                    request.SecCode,
                    request.AmountMinorUnits,
                    request.Currency,
                    request.Direction), ct),

                _ => throw new DomainException(
                    "PAYMENT_RAIL_NOT_IMPLEMENTED",
                    $"Payment rail '{parsedRail}' is scheduled for a subsequent slice.",
                    httpStatusCode: 501)
            };

            return Results.Created($"/api/v1/payments/instructions/{result.Id}", result);
        })
        .WithName("CreatePaymentInstruction")
        .Produces<PaymentInstructionDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/payments/instructions", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListPaymentInstructionsQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListPaymentInstructions")
        .Produces<IReadOnlyList<PaymentInstructionDto>>(StatusCodes.Status200OK);

        group.MapPost("/payments/instructions/{id:guid}/capture", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new CaptureCardPaymentCommand(id), ct);
            return Results.Ok(result);
        })
        .WithName("CaptureCardPayment")
        .Produces<PaymentInstructionDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Public HMAC-SHA256 authenticated webhook ingress (exempt from dev X-Role headers).
        group.MapPost("/webhooks/payments/{provider}", async (
            string provider,
            HttpRequest httpRequest,
            IWebhookSignatureVerifier verifier,
            ISender sender,
            CancellationToken ct) =>
        {
            var rawTimestamp = httpRequest.Headers[WebhookTimestampHeader].FirstOrDefault();
            var rawSignature = httpRequest.Headers[WebhookSignatureHeader].FirstOrDefault();

            if (!long.TryParse(rawTimestamp, out var unixTimestamp) || string.IsNullOrWhiteSpace(rawSignature))
            {
                return Results.Problem(
                    title: "Missing webhook authentication headers",
                    detail: $"Headers '{WebhookTimestampHeader}' and '{WebhookSignatureHeader}' are required.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            using var memory = new MemoryStream();
            await httpRequest.Body.CopyToAsync(memory, ct);
            var rawBytes = memory.ToArray();

            if (!verifier.VerifyHmacSha256(provider, unixTimestamp, rawBytes, rawSignature, DateTimeOffset.UtcNow))
            {
                return Results.Problem(
                    title: "Invalid webhook signature",
                    detail: "HMAC-SHA256 signature verification failed or timestamp exceeded 300-second replay window.",
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            var rawJson = Encoding.UTF8.GetString(rawBytes);
            var payload = JsonSerializer.Deserialize<InboundPaymentWebhookPayload>(rawJson, WebhookJsonOptions);
            if (payload is null || string.IsNullOrWhiteSpace(payload.EventId) || string.IsNullOrWhiteSpace(payload.EventType))
            {
                throw new DomainException("INVALID_WEBHOOK_PAYLOAD", "Webhook payload must include event_id and event_type.", 400);
            }

            var payloadSha256 = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            var result = await sender.Send(new ProcessPaymentWebhookCommand(
                provider,
                payload.EventId,
                payload.EventType,
                payloadSha256,
                rawJson,
                payload.IdempotencyKey,
                payload.ExternalTransactionId,
                payload.ProcessorFeeMinorUnits,
                payload.NetworkReference,
                payload.ReturnOrDisputeCode,
                payload.DisputeFeeMinorUnits,
                payload.Detail), ct);

            return Results.Ok(result);
        })
        .WithName("IngestPaymentWebhook")
        .Produces<WebhookProcessResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status401Unauthorized)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/mocks/rails/modes", (IMockRailModeStore modeStore) =>
        {
            var modes = modeStore.GetAllModes()
                .Select(kvp => new MockRailModeDto(kvp.Key.ToString(), kvp.Value.ToString()))
                .OrderBy(m => m.Rail)
                .ToList();
            return Results.Ok(modes);
        })
        .WithName("GetMockRailModes")
        .Produces<IReadOnlyList<MockRailModeDto>>(StatusCodes.Status200OK);

        group.MapPost("/mocks/rails/{rail}/mode", (
            string rail,
            [FromBody] SetMockRailModeRequest request,
            IRequestContext requestContext,
            IMockRailModeStore modeStore) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Toggling mock payment rail failure modes requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            if (!Enum.TryParse<PaymentRail>(rail.Trim(), ignoreCase: true, out var parsedRail))
            {
                throw new DomainException(
                    "INVALID_PAYMENT_RAIL",
                    $"Invalid payment rail '{rail}'. Allowed: CREDIT_CARD_API, ACH_API.",
                    httpStatusCode: 400);
            }

            if (!Enum.TryParse<MockRailMode>(request.Mode?.Trim(), ignoreCase: true, out var parsedMode))
            {
                throw new DomainException(
                    "INVALID_MOCK_RAIL_MODE",
                    $"Invalid mock rail mode '{request.Mode}'.",
                    httpStatusCode: 400);
            }

            modeStore.SetMode(parsedRail, parsedMode);
            return Results.Ok(new MockRailModeDto(parsedRail.ToString(), parsedMode.ToString()));
        })
        .WithName("SetMockRailMode")
        .Produces<MockRailModeDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        // Local/sandbox helper for Angular /ops UI to simulate HMAC-signed provider webhooks cleanly.
        group.MapPost("/mocks/rails/simulate-webhook", async (
            [FromBody] SimulateWebhookRequest request,
            IRequestContext requestContext,
            IWebhookSignatureVerifier verifier,
            ISender sender,
            CancellationToken ct) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Simulating provider webhooks requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var provider = string.IsNullOrWhiteSpace(request.Provider) ? "card" : request.Provider.Trim().ToLowerInvariant();
            var eventId = string.IsNullOrWhiteSpace(request.EventId)
                ? $"evt_sim_{Guid.CreateVersion7():N}"
                : request.EventId.Trim();

            var payload = new InboundPaymentWebhookPayload(
                EventId: eventId,
                EventType: request.EventType,
                IdempotencyKey: request.IdempotencyKey,
                ExternalTransactionId: request.ExternalTransactionId,
                ProcessorFeeMinorUnits: request.ProcessorFeeMinorUnits,
                NetworkReference: request.NetworkReference,
                ReturnOrDisputeCode: request.ReturnOrDisputeCode,
                DisputeFeeMinorUnits: request.DisputeFeeMinorUnits,
                Detail: request.Detail);

            var rawJson = JsonSerializer.Serialize(payload, WebhookJsonOptions);
            var rawBytes = Encoding.UTF8.GetBytes(rawJson);
            var nowUtc = DateTimeOffset.UtcNow;
            var ts = nowUtc.ToUnixTimeSeconds();
            var sig = verifier.ComputeTestSignature(provider, ts, rawBytes);
            if (!verifier.VerifyHmacSha256(provider, ts, rawBytes, sig, nowUtc))
            {
                throw new DomainException("WEBHOOK_SELF_VERIFY_FAILED", "Simulated webhook HMAC verification failed.", 500);
            }

            var sha256 = Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            var result = await sender.Send(new ProcessPaymentWebhookCommand(
                provider,
                eventId,
                request.EventType,
                sha256,
                rawJson,
                request.IdempotencyKey,
                request.ExternalTransactionId,
                request.ProcessorFeeMinorUnits,
                request.NetworkReference,
                request.ReturnOrDisputeCode,
                request.DisputeFeeMinorUnits,
                request.Detail), ct);

            return Results.Ok(result);
        })
        .WithName("SimulatePaymentWebhook")
        .Produces<WebhookProcessResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}

public sealed record RegisterPaymentInstrumentRequest(
    string InstrumentType,
    string ExternalToken,
    string BrandOrBank,
    string Last4,
    string? RoutingNumber9Digits,
    int? ExpMonth,
    int? ExpYear,
    bool InstantVerified,
    bool IsDefault);

public sealed record VerifyMicroDepositsRequest(
    long AmountAMinorUnits,
    long AmountBMinorUnits);

public sealed record CreatePaymentInstructionRequest(
    string Rail,
    Guid InstrumentId,
    Guid? RenewalOrderId,
    Guid? InvoiceId,
    string? InvoiceKind,
    string? SecCode,
    long AmountMinorUnits,
    string Currency,
    string? Direction,
    bool AutoCapture = false);

public sealed record InboundPaymentWebhookPayload(
    [property: System.Text.Json.Serialization.JsonPropertyName("event_id")] string EventId,
    [property: System.Text.Json.Serialization.JsonPropertyName("event_type")] string EventType,
    [property: System.Text.Json.Serialization.JsonPropertyName("idempotency_key")] string? IdempotencyKey,
    [property: System.Text.Json.Serialization.JsonPropertyName("external_transaction_id")] string? ExternalTransactionId,
    [property: System.Text.Json.Serialization.JsonPropertyName("processor_fee_minor_units")] long? ProcessorFeeMinorUnits,
    [property: System.Text.Json.Serialization.JsonPropertyName("network_reference")] string? NetworkReference,
    [property: System.Text.Json.Serialization.JsonPropertyName("return_or_dispute_code")] string? ReturnOrDisputeCode,
    [property: System.Text.Json.Serialization.JsonPropertyName("dispute_fee_minor_units")] long? DisputeFeeMinorUnits,
    [property: System.Text.Json.Serialization.JsonPropertyName("detail")] string? Detail);

public sealed record SetMockRailModeRequest(string Mode);

public sealed record SimulateWebhookRequest(
    string Provider,
    string EventType,
    string? EventId,
    string? IdempotencyKey,
    string? ExternalTransactionId,
    long? ProcessorFeeMinorUnits,
    string? NetworkReference,
    string? ReturnOrDisputeCode,
    long? DisputeFeeMinorUnits,
    string? Detail);
