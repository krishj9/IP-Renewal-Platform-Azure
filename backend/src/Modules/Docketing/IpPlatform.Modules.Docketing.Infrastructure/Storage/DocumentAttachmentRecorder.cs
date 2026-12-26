using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Docketing.Infrastructure.Storage;

public sealed class DocumentAttachmentRecorder(DocketingDbContext dbContext) : IDocumentAttachmentRecorder
{
    public async Task<DocumentMetadataRecord> RecordAsync(DocumentMetadataRecord record, CancellationToken ct = default)
    {
        var ownerType = Enum.Parse<DocumentOwnerType>(record.OwnerType, ignoreCase: true);

        var attachment = DocumentAttachment.Create(
            record.Id,
            record.TenantId,
            ownerType,
            record.OwnerId,
            record.FileName,
            record.ContentType,
            record.FileSizeBytes,
            record.BlobUri,
            record.Sha256Hash,
            record.UploadedByActorId,
            record.UploadedAtUtc);

        await dbContext.DocumentAttachments.AddAsync(attachment, ct);
        await dbContext.SaveChangesAsync(ct);

        return record with { FileName = attachment.FileName };
    }

    public async Task<bool> ExistsAsync(Guid documentId, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.DocumentAttachments
            .AsNoTracking()
            .AnyAsync(x => x.Id == documentId && x.TenantId == tenantId, ct);
    }
}
