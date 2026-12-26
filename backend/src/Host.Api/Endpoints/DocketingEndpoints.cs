using IpPlatform.Modules.Docketing.Application.Commands.CreateAsset;
using IpPlatform.Modules.Docketing.Application.Commands.UploadDocument;
using IpPlatform.Modules.Docketing.Application.Commands.VerifyDocketEvent;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Queries.DownloadDocument;
using IpPlatform.Modules.Docketing.Application.Queries.ListAssets;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class DocketingEndpoints
{
    public static IEndpointRouteBuilder MapDocketingEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/assets", async (
            [FromBody] CreateAssetRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new CreateAssetCommand(
                request.AssetType,
                request.JurisdictionCode,
                request.Title,
                request.OfficialNumber,
                request.GrantDate,
                request.FilingDate);

            var result = await sender.Send(command, ct);
            return Results.Created($"/api/v1/assets/{result.Asset.Id}", result);
        })
        .WithName("CreateAsset")
        .Produces<CreateAssetResultDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/assets", async (
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new ListAssetsQuery(), ct);
            return Results.Ok(result);
        })
        .WithName("ListAssets")
        .Produces<IReadOnlyList<IpAssetDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapPost("/documents", async (
            [FromForm] string ownerType,
            [FromForm] Guid ownerId,
            IFormFile file,
            ISender sender,
            CancellationToken ct) =>
        {
            await using var stream = file.OpenReadStream();
            var command = new UploadDocumentCommand(
                ownerType,
                ownerId,
                file.FileName,
                file.ContentType,
                file.Length,
                stream);

            var result = await sender.Send(command, ct);
            return Results.Created($"/api/v1/documents/{result.Id}/download", result);
        })
        .DisableAntiforgery()
        .WithName("UploadDocument")
        .Produces<DocumentAttachmentDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapGet("/documents/{id:guid}/download", async (
            Guid id,
            HttpResponse response,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new DownloadDocumentQuery(id), ct);
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers["X-Document-Sha256"] = result.Sha256Hash;
            return Results.File(result.Content, result.ContentType, result.FileName);
        })
        .WithName("DownloadDocument")
        .Produces(StatusCodes.Status200OK, contentType: "application/pdf")
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound);

        group.MapPost("/docket-events/{id:guid}/verify", async (
            Guid id,
            ISender sender,
            CancellationToken ct) =>
        {
            var result = await sender.Send(new VerifyDocketEventCommand(id), ct);
            return Results.Ok(result);
        })
        .WithName("VerifyDocketEvent")
        .Produces<VerifyDocketEventResultDto>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status404NotFound)
        .ProducesProblem(StatusCodes.Status409Conflict);

        return app;
    }
}

public sealed record CreateAssetRequest(
    string AssetType,
    string JurisdictionCode,
    string Title,
    string OfficialNumber,
    DateOnly GrantDate,
    DateOnly? FilingDate);
