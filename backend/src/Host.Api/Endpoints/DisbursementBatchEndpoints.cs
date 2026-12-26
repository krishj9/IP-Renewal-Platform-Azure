using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.GenerateAndUploadNachaBatch;
using IpPlatform.Modules.Payments.Application.Commands.GenerateAndUploadVirtualCardBatch;
using IpPlatform.Modules.Payments.Application.Commands.IngestBankFunctionalAck;
using IpPlatform.Modules.Payments.Application.Commands.IngestNachaReturnFile;
using IpPlatform.Modules.Payments.Application.Commands.IngestVirtualCardSettlementFile;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Application.Queries.ListDisbursementBatches;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class DisbursementBatchEndpoints
{
    public static IEndpointRouteBuilder MapDisbursementBatchEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/payments/batches/nacha/dispatch", async (
            [FromBody] DispatchNachaBatchRequest? request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new GenerateAndUploadNachaBatchCommand(
                request?.SecCode,
                request?.RenewalOrderIds), ct);

            return result is null
                ? Results.Ok(new { message = "No APPROVED orders waiting for NACHA dispatch." })
                : Results.Created($"/api/v1/payments/batches/{result.Id}", result);
        })
        .WithName("DispatchNachaBatch")
        .Produces<DisbursementBatchDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status200OK);

        group.MapPost("/payments/batches/virtual-card/dispatch", async (
            [FromBody] DispatchVirtualCardBatchRequest? request,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new GenerateAndUploadVirtualCardBatchCommand(
                request?.RenewalOrderIds), ct);

            return result is null
                ? Results.Ok(new { message = "No APPROVED orders waiting for Virtual Card dispatch." })
                : Results.Created($"/api/v1/payments/batches/{result.Id}", result);
        })
        .WithName("DispatchVirtualCardBatch")
        .Produces<DisbursementBatchDto>(StatusCodes.Status201Created)
        .Produces(StatusCodes.Status200OK);

        group.MapGet("/payments/batches", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListDisbursementBatchesQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListDisbursementBatches")
        .Produces<IReadOnlyList<DisbursementBatchDto>>(StatusCodes.Status200OK);

        group.MapPost("/payments/batches/ingest-inbound", async (
            IRequestContext requestContext,
            ISender sender,
            CancellationToken ct) =>
        {
            if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
            {
                throw new DomainException(
                    "FORBIDDEN_ROLE",
                    "Ingesting inbound SFTP bank files requires PLATFORM_OPS, FINANCE_APPROVER, or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var ack = await sender.Send(new IngestBankFunctionalAckCommand(), ct);
            var ret = await sender.Send(new IngestNachaReturnFileCommand(), ct);
            var vcard = await sender.Send(new IngestVirtualCardSettlementFileCommand(), ct);

            return Results.Ok(new BankInboundIngestionResultDto(
                FilesProcessed: ack.FilesProcessed + ret.FilesProcessed + vcard.FilesProcessed,
                ItemsUpdated: ack.ItemsUpdated + ret.ItemsUpdated + vcard.ItemsUpdated,
                ExceptionsOpened: ack.ExceptionsOpened + ret.ExceptionsOpened + vcard.ExceptionsOpened,
                SummaryNotes: [.. ack.SummaryNotes, .. ret.SummaryNotes, .. vcard.SummaryNotes]));
        })
        .WithName("IngestBankSftpInbound")
        .Produces<BankInboundIngestionResultDto>(StatusCodes.Status200OK);

        // Local/sandbox helper: drops a real PGP-signed bank file into atmoz/sftp and immediately runs ingestion.
        group.MapPost("/mocks/bank-sftp/simulate-inbound", async (
            [FromBody] SimulateBankSftpInboundRequest request,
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
                    "Simulating inbound bank SFTP files requires PLATFORM_OPS or SYSTEM role.",
                    httpStatusCode: 403);
            }

            var kind = request.FileKind?.Trim().ToUpperInvariant() ?? string.Empty;
            var stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");

            switch (kind)
            {
                case "ACK":
                case "NAK":
                {
                    var status = kind == "ACK" ? "ACCEPTED" : "REJECTED_SYNTAX";
                    var detail = string.IsNullOrWhiteSpace(request.Detail)
                        ? (kind == "ACK" ? "ODFI syntax check passed." : "ODFI rejected file header or block count.")
                        : request.Detail.Trim();
                    var plain = Encoding.UTF8.GetBytes($"ACK|{request.BatchNumber}|{status}|{detail}\n");
                    var encrypted = await pgpCryptoService.EncryptAsBankForInboundAsync($"BANK_ACK_{stamp}.txt", plain, ct);
                    await sftpTransport.UploadAtomicWithChecksumAsync("inbound/nacha/ack", encrypted, ct);
                    var res = await sender.Send(new IngestBankFunctionalAckCommand(), ct);
                    return Results.Ok(res);
                }

                case "NACHA_RETURN":
                {
                    var returnCode = (request.ReturnCode ?? "R02").Trim().ToUpperInvariant().PadRight(3)[..3];
                    var trace = (request.TraceOrIdempotencyKey ?? string.Empty).Trim().PadRight(15)[..15];
                    // Strict 94-byte NACHA Return Addenda Record Type '799'
                    var rec799 = $"799{returnCode}{trace}{DateTime.UtcNow:yyMMdd}{new string(' ', 67)}";
                    var plain = Encoding.ASCII.GetBytes(rec799 + "\n");
                    var encrypted = await pgpCryptoService.EncryptAsBankForInboundAsync($"BANK_RET_{stamp}.ach", plain, ct);
                    await sftpTransport.UploadAtomicWithChecksumAsync("inbound/nacha/returns", encrypted, ct);
                    var res = await sender.Send(new IngestNachaReturnFileCommand(), ct);
                    return Results.Ok(res);
                }

                case "VCARD_SETTLEMENT":
                {
                    var outcome = string.IsNullOrWhiteSpace(request.ReturnCode) ? "CLEARED" : request.ReturnCode.Trim().ToUpperInvariant();
                    var detail = string.IsNullOrWhiteSpace(request.Detail) ? "Virtual card settlement processed." : request.Detail.Trim();
                    var plain = Encoding.UTF8.GetBytes($"S|{request.TraceOrIdempotencyKey}|{outcome}|{request.SettledAmountMinorUnits ?? 0}|{detail}\n");
                    var encrypted = await pgpCryptoService.EncryptAsBankForInboundAsync($"VCARD_SET_{stamp}.psv", plain, ct);
                    await sftpTransport.UploadAtomicWithChecksumAsync("inbound/vcard/settlement", encrypted, ct);
                    var res = await sender.Send(new IngestVirtualCardSettlementFileCommand(), ct);
                    return Results.Ok(res);
                }

                default:
                    throw new DomainException(
                        "INVALID_INBOUND_FILE_KIND",
                        $"Invalid fileKind '{request.FileKind}'. Allowed: ACK, NAK, NACHA_RETURN, VCARD_SETTLEMENT.",
                        httpStatusCode: 400);
            }
        })
        .WithName("SimulateBankSftpInbound")
        .Produces<BankInboundIngestionResultDto>(StatusCodes.Status200OK);

        return app;
    }
}

public sealed record DispatchNachaBatchRequest(
    string? SecCode,
    IReadOnlyList<Guid>? RenewalOrderIds);

public sealed record DispatchVirtualCardBatchRequest(
    IReadOnlyList<Guid>? RenewalOrderIds);

public sealed record SimulateBankSftpInboundRequest(
    string FileKind,
    string? BatchNumber,
    string? TraceOrIdempotencyKey,
    string? ReturnCode,
    long? SettledAmountMinorUnits,
    string? Detail);
