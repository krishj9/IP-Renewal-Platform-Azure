using Microsoft.AspNetCore.Mvc;
using MockBank.Application.Dtos;
using MockBank.Application.Services;
using MockBank.Domain;

namespace MockBank.Host.Endpoints;

public static class GatewayEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    public const string MockBehaviorHeader = "X-Mock-Behavior";

    public static IEndpointRouteBuilder MapGatewayEndpoints(this IEndpointRouteBuilder app)
    {
        var gw = app.MapGroup("/mock-gw/v1");

        // --- Credit Card & Vault Tokenization ---

        gw.MapPost("/tokens", async (
            [FromBody] CreateTokenRequest request,
            HttpRequest httpRequest,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var behavior = httpRequest.Headers[MockBehaviorHeader].FirstOrDefault();
            var result = await service.CreateTokenAsync(request, behavior, ct);
            return Results.Created($"/mock-gw/v1/tokens/{result.Token}", result);
        })
        .WithName("CreateVaultToken")
        .Produces<VaultTokenDto>(StatusCodes.Status201Created);

        gw.MapPost("/charges", async (
            [FromBody] CreateChargeRequest request,
            HttpRequest httpRequest,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var key = httpRequest.Headers[IdempotencyKeyHeader].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new MockBankException("MISSING_IDEMPOTENCY_KEY", $"Header '{IdempotencyKeyHeader}' is required.");
            }

            var behavior = httpRequest.Headers[MockBehaviorHeader].FirstOrDefault();
            var result = await service.CreateChargeAsync(key, request, behavior, ct);
            return result.Status == "DECLINED"
                ? Results.Json(result, statusCode: StatusCodes.Status402PaymentRequired)
                : Results.Created($"/mock-gw/v1/charges/{result.ExternalChargeId}", result);
        })
        .WithName("CreateCharge")
        .Produces<GatewayChargeDto>(StatusCodes.Status201Created)
        .Produces<GatewayChargeDto>(StatusCodes.Status402PaymentRequired);

        gw.MapPost("/charges/{chargeId}/capture", async (
            string chargeId,
            [FromBody] CaptureChargeRequest? request,
            HttpRequest httpRequest,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var key = httpRequest.Headers[IdempotencyKeyHeader].FirstOrDefault() ?? string.Empty;
            var behavior = httpRequest.Headers[MockBehaviorHeader].FirstOrDefault();
            var result = await service.CaptureChargeAsync(chargeId, key, request, behavior, ct);
            return Results.Ok(result);
        })
        .WithName("CaptureCharge")
        .Produces<GatewayChargeDto>(StatusCodes.Status200OK);

        gw.MapPost("/charges/{chargeId}/refund", async (
            string chargeId,
            [FromBody] RefundChargeRequest request,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var result = await service.RefundChargeAsync(chargeId, request, ct);
            return Results.Ok(result);
        })
        .WithName("RefundCharge")
        .Produces<GatewayChargeDto>(StatusCodes.Status200OK);

        gw.MapPost("/charges/{chargeId}/void", async (
            string chargeId,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var result = await service.VoidChargeAsync(chargeId, ct);
            return Results.Ok(result);
        })
        .WithName("VoidCharge")
        .Produces<GatewayChargeDto>(StatusCodes.Status200OK);

        gw.MapGet("/charges", async (
            [FromQuery(Name = "idempotency_key")] string idempotencyKey,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var result = await service.InquireChargeAsync(idempotencyKey, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        })
        .WithName("InquireCharge")
        .Produces<GatewayChargeDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        // --- B2B ACH REST API ---

        gw.MapPost("/ach/accounts/verify", async (
            [FromBody] VerifyBankAccountRequest request,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var result = await service.VerifyBankAccountAsync(request, ct);
            return Results.Ok(result);
        })
        .WithName("VerifyAchAccount")
        .Produces<VerifyBankAccountResponse>(StatusCodes.Status200OK);

        gw.MapPost("/ach/transfers", async (
            [FromBody] SubmitAchTransferRequest request,
            HttpRequest httpRequest,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var key = httpRequest.Headers[IdempotencyKeyHeader].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(key))
            {
                throw new MockBankException("MISSING_IDEMPOTENCY_KEY", $"Header '{IdempotencyKeyHeader}' is required.");
            }

            var behavior = httpRequest.Headers[MockBehaviorHeader].FirstOrDefault();
            var result = await service.SubmitAchTransferAsync(key, request, behavior, ct);
            return Results.Accepted($"/mock-gw/v1/ach/transfers?idempotency_key={Uri.EscapeDataString(result.IdempotencyKey)}", result);
        })
        .WithName("SubmitAchTransfer")
        .Produces<AchTransferDto>(StatusCodes.Status202Accepted);

        gw.MapGet("/ach/transfers", async (
            [FromQuery(Name = "idempotency_key")] string idempotencyKey,
            MockBankGatewayService service,
            CancellationToken ct) =>
        {
            var result = await service.InquireAchTransferAsync(idempotencyKey, ct);
            return result is null ? Results.NotFound() : Results.Ok(result);
        })
        .WithName("InquireAchTransfer")
        .Produces<AchTransferDto>(StatusCodes.Status200OK)
        .Produces(StatusCodes.Status404NotFound);

        return app;
    }
}
