using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.DecidePositivePayException;
using IpPlatform.Modules.Payments.Application.Commands.EnforcePositivePayCutoffDefaults;
using IpPlatform.Modules.Payments.Application.Commands.IngestPositivePayExceptions;
using IpPlatform.Modules.Payments.Application.Commands.TransmitPositivePayIssueBatch;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Application.Queries.ListPositivePayExceptions;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class PositivePayEndpoints
{
    public static IEndpointRouteBuilder MapPositivePayEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/payments/positive-pay/issues/transmit", async (
            [FromBody] TransmitPositivePayIssuesRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new TransmitPositivePayIssueBatchCommand(request.Items), ct);
            return Results.Created("/api/v1/ops/positive-pay/exceptions", result);
        })
        .WithName("TransmitPositivePayIssueBatch")
        .Produces<PositivePayTransmitResultDto>(StatusCodes.Status201Created);

        group.MapGet("/ops/positive-pay/exceptions", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListPositivePayExceptionsQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListPositivePayExceptions")
        .Produces<IReadOnlyList<PositivePayExceptionDto>>(StatusCodes.Status200OK);

        group.MapPost("/ops/positive-pay/exceptions/ingest", async (
            IRequestContext requestContext,
            ISender sender,
            CancellationToken ct) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Ingesting inbound Positive Pay exception files requires PLATFORM_OPS, FINANCE_APPROVER, or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var ingested = await sender.Send(new IngestPositivePayExceptionsCommand(), ct);
            return Results.Ok(ingested);
        })
        .WithName("IngestPositivePayExceptions")
        .Produces<IReadOnlyList<PositivePayExceptionDto>>(StatusCodes.Status200OK);

        group.MapPost("/ops/positive-pay/exceptions/{id:guid}/decide", async (
            Guid id,
            [FromBody] DecidePositivePayRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new DecidePositivePayExceptionCommand(id, request.Decision, request.Notes), ct);
            return Results.Ok(result);
        })
        .WithName("DecidePositivePayException")
        .Produces<PositivePayExceptionDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/ops/positive-pay/enforce-cutoff", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new EnforcePositivePayCutoffDefaultsCommand(), ct);
            return Results.Ok(result);
        })
        .WithName("EnforcePositivePayCutoff")
        .Produces<PositivePayCutoffEnforcementResultDto>(StatusCodes.Status200OK);

        // Local/sandbox helper: drops a real PGP-signed bank Positive Pay exception file onto SFTP and ingests it.
        group.MapPost("/mocks/positive-pay/simulate-exception", async (
            [FromBody] SimulatePositivePayExceptionsRequest request,
            IRequestContext requestContext,
            IPgpCryptoService pgpCryptoService,
            IBankSftpTransport sftpTransport,
            ISender sender,
            CancellationToken ct) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Simulating inbound Positive Pay exception files requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var sb = new StringBuilder();
            foreach (var item in request.Exceptions)
            {
                var cutoff = item.CutoffAtUtc ?? DateTimeOffset.UtcNow.AddHours(3);
                sb.Append("E|")
                    .Append(item.BankItemReference).Append('|')
                    .Append(item.InstrumentKind).Append('|')
                    .Append(item.PresentedSerialOrCompanyId).Append('|')
                    .Append(item.PresentedPayeeName).Append('|')
                    .Append(item.PresentedAmountMinorUnits).Append('|')
                    .Append(item.Currency).Append('|')
                    .Append(item.MismatchReason).Append('|')
                    .Append(cutoff.ToString("O"))
                    .Append('\n');
            }

            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            var encrypted = await pgpCryptoService.EncryptAsBankForInboundAsync(
                $"PPAY_EXC_{stamp}.txt",
                Encoding.UTF8.GetBytes(sb.ToString()),
                ct);
            await sftpTransport.UploadAtomicWithChecksumAsync("inbound/positive-pay/exceptions", encrypted, ct);

            var ingested = await sender.Send(new IngestPositivePayExceptionsCommand(), ct);
            return Results.Ok(ingested);
        })
        .WithName("SimulatePositivePayException")
        .Produces<IReadOnlyList<PositivePayExceptionDto>>(StatusCodes.Status200OK);

        return app;
    }
}

public sealed record TransmitPositivePayIssuesRequest(IReadOnlyList<PositivePayIssueInput> Items);

public sealed record DecidePositivePayRequest(string Decision, string? Notes);

public sealed record SimulatedPositivePayItem(
    string BankItemReference,
    string InstrumentKind,
    string PresentedSerialOrCompanyId,
    string PresentedPayeeName,
    long PresentedAmountMinorUnits,
    string Currency,
    string MismatchReason,
    DateTimeOffset? CutoffAtUtc);

public sealed record SimulatePositivePayExceptionsRequest(IReadOnlyList<SimulatedPositivePayItem> Exceptions);
