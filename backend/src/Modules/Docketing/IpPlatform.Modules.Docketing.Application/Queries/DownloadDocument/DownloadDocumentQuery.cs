using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Queries.DownloadDocument;

public sealed record DownloadDocumentQuery(Guid DocumentId) : IRequest<DownloadDocumentResultDto>;

public sealed class DownloadDocumentQueryHandler(
    IRequestContext requestContext,
    IDocumentAttachmentRepository documentRepository,
    IFileStorageService fileStorageService)
    : IRequestHandler<DownloadDocumentQuery, DownloadDocumentResultDto>
{
    public async Task<DownloadDocumentResultDto> Handle(DownloadDocumentQuery query, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to download a document.",
                httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.IpManager or Roles.FinanceApprover or Roles.PlatformOps))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "A tenant-scoped user role is required to download documents.",
                httpStatusCode: 403);
        }

        // Strict tenant-scoped lookup: returns 404 for cross-tenant requests to avoid existence leakage.
        var attachment = await documentRepository.GetByIdAsync(query.DocumentId, tenantId, ct);
        if (attachment is null)
        {
            throw new DomainException(
                "DOCUMENT_NOT_FOUND",
                "Document was not found for this tenant.",
                httpStatusCode: 404);
        }

        var blob = await fileStorageService.DownloadAsync(tenantId, attachment.BlobUri, ct);
        if (blob is null)
        {
            throw new DomainException(
                "DOCUMENT_NOT_FOUND",
                "Document content was not found for this tenant.",
                httpStatusCode: 404);
        }

        return new DownloadDocumentResultDto(
            blob.Content,
            attachment.FileName,
            blob.ContentType,
            attachment.Sha256Hash,
            blob.FileSizeBytes);
    }
}
