namespace IpPlatform.BuildingBlocks.Application.Abstractions;

public sealed record StoredBlobResult(
    string BlobUri,
    string Sha256Hash,
    long FileSizeBytes);

public sealed record DownloadedBlobResult(
    Stream Content,
    string ContentType,
    long FileSizeBytes);

public interface IFileStorageService
{
    Task<StoredBlobResult> UploadAsync(
        Guid tenantId,
        string ownerType,
        Guid documentId,
        Stream content,
        string contentType,
        CancellationToken ct = default);

    Task<DownloadedBlobResult?> DownloadAsync(
        Guid tenantId,
        string blobUri,
        CancellationToken ct = default);
}

public sealed record DocumentMetadataRecord(
    Guid Id,
    Guid TenantId,
    string OwnerType,
    Guid OwnerId,
    string FileName,
    string ContentType,
    long FileSizeBytes,
    string BlobUri,
    string Sha256Hash,
    string UploadedByActorId,
    DateTimeOffset UploadedAtUtc);

/// <summary>
/// Cross-module contract implemented by Docketing.Infrastructure so Payments can register
/// official PTO Receipt PDFs and serve them through GET /api/v1/documents/{id}/download.
/// </summary>
public interface IDocumentAttachmentRecorder
{
    Task<DocumentMetadataRecord> RecordAsync(DocumentMetadataRecord record, CancellationToken ct = default);
    Task<bool> ExistsAsync(Guid documentId, Guid tenantId, CancellationToken ct = default);
}
