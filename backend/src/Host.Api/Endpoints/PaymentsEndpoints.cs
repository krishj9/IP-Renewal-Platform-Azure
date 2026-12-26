using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Application.Queries.ListExceptions;
using IpPlatform.Modules.Payments.Application.Commands.ApproveRenewal;
using IpPlatform.Modules.Payments.Application.Commands.DispatchBulkBatch;
using IpPlatform.Modules.Payments.Application.Commands.InstructRenewal;
using IpPlatform.Modules.Payments.Application.Commands.ResolveException;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Application.Queries.ListRenewals;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class PaymentsEndpoints
{
    public static IEndpointRouteBuilder MapPaymentsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapGet("/renewals", async (ISender sender, CancellationToken ct) =>
        {
            var result = await sender.Send(new ListRenewalsQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListRenewals")
        .Produces<IReadOnlyList<RenewalOrderDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/renewals/{id:guid}/instruct", async (
            Guid id,
            [FromBody] InstructRenewalRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new InstructRenewalCommand(id, request.Decision), ct);
            return Results.Ok(result);
        })
        .WithName("InstructRenewal")
        .Produces<RenewalOrderDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/renewals/{id:guid}/approve", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ApproveRenewalCommand(id), ct);
            return Results.Ok(result);
        })
        .WithName("ApproveRenewal")
        .Produces<RenewalOrderDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/renewals/bulk/dispatch", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new DispatchBulkBatchCommand(), ct);
            return Results.Ok(result);
        })
        .WithName("DispatchBulkBatch")
        .Produces<BulkDispatchResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("/ops/exceptions", async (
            [FromQuery] string? status,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListExceptionsQuery(status), ct);
            return Results.Ok(result);
        })
        .WithName("ListExceptions")
        .Produces<IReadOnlyList<ExceptionTicketSummary>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/ops/exceptions/{id:guid}/resolve", async (
            Guid id,
            [FromBody] ResolveExceptionRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ResolveExceptionCommand(
                id,
                request.Action,
                request.ReceiptDocumentId,
                request.ExternalReceiptReference,
                request.ActualPtoFeeMinorUnits,
                request.ActualAgentFeeMinorUnits,
                request.Notes), ct);
            return Results.Ok(result);
        })
        .WithName("ResolveException")
        .Produces<ResolveExceptionResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/mocks/pto/modes", (IMockPtoModeStore modeStore) =>
        {
            var modes = modeStore.GetAllModes()
                .Select(kvp => new MockPtoModeDto(kvp.Key.ToString(), kvp.Value.ToString()))
                .OrderBy(m => m.Channel)
                .ToList();
            return Results.Ok(modes);
        })
        .WithName("GetMockPtoModes")
        .Produces<IReadOnlyList<MockPtoModeDto>>(StatusCodes.Status200OK);

        group.MapPost("/mocks/pto/{channel}/mode", (
            string channel,
            [FromBody] SetMockPtoModeRequest request,
            IRequestContext requestContext,
            IMockPtoModeStore modeStore) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Toggling mock PTO failure modes requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            if (!Enum.TryParse<PtoChannel>(channel.Trim(), ignoreCase: true, out var parsedChannel))
            {
                throw new DomainException(
                    "INVALID_PTO_CHANNEL",
                    $"Invalid PTO channel '{channel}'. Allowed: API_REST, BULK_CSV, LOCAL_AGENT.",
                    httpStatusCode: 400);
            }

            if (!Enum.TryParse<MockPtoMode>(request.Mode?.Trim(), ignoreCase: true, out var parsedMode))
            {
                throw new DomainException(
                    "INVALID_MOCK_MODE",
                    $"Invalid mock PTO mode '{request.Mode}'. Allowed: SUCCESS, TIMEOUT, HTTP_500, INSUFFICIENT_FUNDS, PARTIAL_FAIL, FEE_VARIANCE.",
                    httpStatusCode: 400);
            }

            modeStore.SetMode(parsedChannel, parsedMode);
            return Results.Ok(new MockPtoModeDto(parsedChannel.ToString(), parsedMode.ToString()));
        })
        .WithName("SetMockPtoMode")
        .Produces<MockPtoModeDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}

public sealed record InstructRenewalRequest(string Decision);

public sealed record ResolveExceptionRequest(
    string Action,
    Guid? ReceiptDocumentId,
    string? ExternalReceiptReference,
    long? ActualPtoFeeMinorUnits,
    long? ActualAgentFeeMinorUnits,
    string? Notes);

public sealed record SetMockPtoModeRequest(string Mode);
