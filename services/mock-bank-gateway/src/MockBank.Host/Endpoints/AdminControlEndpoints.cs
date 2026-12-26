using Microsoft.AspNetCore.Mvc;
using MockBank.Application.Dtos;
using MockBank.Application.Ports;
using MockBank.Application.Services;

namespace MockBank.Host.Endpoints;

public static class AdminControlEndpoints
{
    public static IEndpointRouteBuilder MapAdminControlEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/mock-gw/admin");

        admin.MapGet("/mode", async (MockBankGatewayService service, CancellationToken ct) =>
            Results.Ok(await service.ListSimulationModesAsync(ct)))
            .WithName("GetSimulationModes")
            .Produces<IReadOnlyList<SimulationModeDto>>(StatusCodes.Status200OK);

        admin.MapPost("/mode", async (
            [FromBody] SetSimulationModeRequest request,
            MockBankGatewayService service,
            CancellationToken ct) =>
            Results.Ok(await service.SetSimulationModeAsync(request, ct)))
            .WithName("SetSimulationMode")
            .Produces<SimulationModeDto>(StatusCodes.Status200OK);

        admin.MapPost("/trigger-settlement", async (
            [FromBody] TriggerSettlementRequest? request,
            MockBankGatewayService service,
            CancellationToken ct) =>
            Results.Ok(await service.TriggerAchSettlementAsync(
                request ?? new TriggerSettlementRequest(),
                onlyDueByClock: false,
                ct)))
            .WithName("TriggerAchSettlement")
            .Produces<TriggerSettlementResult>(StatusCodes.Status200OK);

        admin.MapPost("/dispatch-webhooks", async (MockBankGatewayService service, CancellationToken ct) =>
            Results.Ok(new { delivered = await service.DispatchDueWebhooksAsync(ct) }))
            .WithName("DispatchDueWebhooks");

        admin.MapPost("/poll-sftp-now", async (BankSftpBatchAndTreasuryService sftpService, CancellationToken ct) =>
            Results.Ok(await sftpService.PollAndProcessAllAsync(ct)))
            .WithName("PollSftpNow")
            .Produces<SftpPollSummary>(StatusCodes.Status200OK);

        admin.MapPost("/trigger-positive-pay-exception", async (
            [FromBody] TriggerPositivePayExceptionRequest request,
            BankSftpBatchAndTreasuryService sftpService,
            CancellationToken ct) =>
            Results.Created("/mock-gw/admin/state", await sftpService.TriggerPositivePayExceptionAsync(request, ct)))
            .WithName("TriggerPositivePayException")
            .Produces<PositivePaySimulatedExceptionDto>(StatusCodes.Status201Created);

        admin.MapPost("/generate-bai2", async (
            [FromBody] GenerateBai2Request? request,
            BankSftpBatchAndTreasuryService sftpService,
            CancellationToken ct) =>
            Results.Ok(await sftpService.GenerateAndDropBai2StatementAsync(request ?? new GenerateBai2Request(), ct)))
            .WithName("GenerateBai2Statement")
            .Produces<GenerateBai2Result>(StatusCodes.Status200OK);

        admin.MapGet("/state", async (IMockBankStore store, CancellationToken ct) =>
            Results.Ok(await store.GetStateSnapshotAsync(ct)))
            .WithName("GetMockBankState");

        admin.MapPost("/reset", async (IMockBankStore store, CancellationToken ct) =>
        {
            await store.ResetAllAsync(ct);
            return Results.Ok(new { reset = true });
        })
        .WithName("ResetMockBankState");

        return app;
    }
}
