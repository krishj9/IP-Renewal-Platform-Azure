using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.IngestBai2Statement;
using IpPlatform.Modules.Payments.Application.Commands.ResolveSuspenseEntry;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Application.Queries.GetCashReconciliationSummary;
using IpPlatform.Modules.Payments.Application.Queries.ListSuspenseEntries;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class Bai2ReconciliationEndpoints
{
    public static IEndpointRouteBuilder MapBai2ReconciliationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/ops/reconciliation/bai2/ingest", async (
            [FromBody] IngestBai2Request? request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new IngestBai2StatementCommand(
                request?.RawBai2Content,
                request?.PollSftp ?? false), ct);
            return Results.Ok(result);
        })
        .WithName("IngestBai2Statement")
        .Produces<Bai2IngestResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        group.MapGet("/ops/reconciliation/summary", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new GetCashReconciliationSummaryQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("GetCashReconciliationSummary")
        .Produces<CashReconciliationSummaryDto>(StatusCodes.Status200OK);

        group.MapGet("/ops/reconciliation/suspense", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListSuspenseEntriesQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListSuspenseEntries")
        .Produces<IReadOnlyList<SuspenseLedgerEntryDto>>(StatusCodes.Status200OK);

        group.MapPost("/ops/reconciliation/suspense/{id:guid}/resolve", async (
            Guid id,
            [FromBody] ResolveSuspenseRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ResolveSuspenseEntryCommand(id, request.ResolutionStatus, request.Notes), ct);
            return Results.Ok(result);
        })
        .WithName("ResolveSuspenseEntry")
        .Produces<SuspenseLedgerEntryDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        // Local/sandbox helper: drops a real PGP-encrypted BAI2 file into atmoz/sftp:/upload/inbound/bai2 and runs ingestion.
        group.MapPost("/mocks/bai2/drop-and-ingest", async (
            [FromBody] DropBai2Request request,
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
                    "Dropping simulated BAI2 bank files requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            var encrypted = await pgpCryptoService.EncryptAsBankForInboundAsync(
                $"BAI2_{stamp}.bai2",
                Encoding.ASCII.GetBytes(request.RawBai2Content),
                ct);
            await sftpTransport.UploadAtomicWithChecksumAsync("inbound/bai2", encrypted, ct);

            var result = await sender.Send(new IngestBai2StatementCommand(RawBai2Content: null, PollSftp: true), ct);
            return Results.Ok(result);
        })
        .WithName("DropAndIngestBai2")
        .Produces<Bai2IngestResultDto>(StatusCodes.Status200OK);

        return app;
    }
}

public sealed record IngestBai2Request(string? RawBai2Content, bool PollSftp = false);
public sealed record ResolveSuspenseRequest(string ResolutionStatus, string Notes);
public sealed record DropBai2Request(string RawBai2Content);
