using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.Events;

namespace IpPlatform.Modules.Docketing.Domain.Aggregates;

public sealed class DocumentAttachment : AggregateRoot<Guid>
{
    public const string PdfContentType = "application/pdf";
    public const long MaxFileSizeBytes = 20L * 1024L * 1024L;

    public Guid TenantId { get; private set; }
    public DocumentOwnerType OwnerType { get; private set; }
    public Guid OwnerId { get; private set; }
    public string FileName { get; private set; } = string.Empty;
    public string ContentType { get; private set; } = PdfContentType;
    public long FileSizeBytes { get; private set; }
    public string BlobUri { get; private set; } = string.Empty;
    public string Sha256Hash { get; private set; } = string.Empty;
    public string UploadedByActorId { get; private set; } = string.Empty;
    public DateTimeOffset UploadedAtUtc { get; private set; }

    private DocumentAttachment()
    {
    }

    private DocumentAttachment(
        Guid id,
        Guid tenantId,
        DocumentOwnerType ownerType,
        Guid ownerId,
        string fileName,
        string contentType,
        long fileSizeBytes,
        string blobUri,
        string sha256Hash,
        string uploadedByActorId,
        DateTimeOffset uploadedAtUtc) : base(id)
    {
        TenantId = tenantId;
        OwnerType = ownerType;
        OwnerId = ownerId;
        FileName = fileName;
        ContentType = contentType;
        FileSizeBytes = fileSizeBytes;
        BlobUri = blobUri;
        Sha256Hash = sha256Hash;
        UploadedByActorId = uploadedByActorId;
        UploadedAtUtc = uploadedAtUtc;
    }

    public static DocumentAttachment Create(
        Guid id,
        Guid tenantId,
        DocumentOwnerType ownerType,
        Guid ownerId,
        string fileName,
        string contentType,
        long fileSizeBytes,
        string blobUri,
        string sha256Hash,
        string uploadedByActorId,
        DateTimeOffset uploadedAtUtc)
    {
        if (id == Guid.Empty)
        {
            throw new DomainException("INVALID_DOCUMENT_ID", "Document ID is required.", httpStatusCode: 400);
        }

        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.", httpStatusCode: 400);
        }

        if (ownerId == Guid.Empty)
        {
            throw new DomainException("INVALID_OWNER_ID", "Document owner ID is required.", httpStatusCode: 400);
        }

        var normalizedContentType = contentType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!string.Equals(normalizedContentType, PdfContentType, StringComparison.Ordinal))
        {
            throw new DomainException(
                "INVALID_CONTENT_TYPE",
                "Only PDF attachments ('application/pdf') are supported.",
                httpStatusCode: 400);
        }

        if (fileSizeBytes <= 0 || fileSizeBytes > MaxFileSizeBytes)
        {
            throw new DomainException(
                "INVALID_FILE_SIZE",
                $"PDF file size must be between 1 byte and {MaxFileSizeBytes / (1024 * 1024)} MB.",
                httpStatusCode: 400);
        }

        var normalizedHash = sha256Hash?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalizedHash.Length != 64 || !normalizedHash.All(Uri.IsHexDigit))
        {
            throw new DomainException(
                "INVALID_SHA256_HASH",
                "SHA-256 hash must be a 64-character hexadecimal string.",
                httpStatusCode: 400);
        }

        if (string.IsNullOrWhiteSpace(blobUri) || blobUri.Length > 1000)
        {
            throw new DomainException("INVALID_BLOB_URI", "Valid blob URI is required.", httpStatusCode: 400);
        }

        if (string.IsNullOrWhiteSpace(uploadedByActorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Uploader actor ID is required.", httpStatusCode: 400);
        }

        var sanitizedFileName = SanitizeFileName(fileName);

        var attachment = new DocumentAttachment(
            id,
            tenantId,
            ownerType,
            ownerId,
            sanitizedFileName,
            normalizedContentType,
            fileSizeBytes,
            blobUri.Trim(),
            normalizedHash,
            uploadedByActorId.Trim(),
            uploadedAtUtc);

        attachment.RaiseDomainEvent(new DocumentAttachedDomainEvent(
            Guid.CreateVersion7(),
            uploadedAtUtc,
            attachment.TenantId,
            attachment.Id,
            attachment.OwnerType,
            attachment.OwnerId,
            attachment.Sha256Hash));

        return attachment;
    }

    public static string SanitizeFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return "document.pdf";
        }

        // Strip any directory components (both Unix and Windows separators) and control chars.
        var leaf = fileName.Replace('\\', '/').Split('/').Last().Trim();
        var cleaned = new string(leaf.Where(c => !char.IsControl(c) && c != '"' && c != ':' && c != '*' && c != '?').ToArray()).Trim();

        if (string.IsNullOrWhiteSpace(cleaned) || cleaned is "." or "..")
        {
            return "document.pdf";
        }

        if (!cleaned.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
        {
            cleaned += ".pdf";
        }

        return cleaned.Length > 255
            ? cleaned[..251] + ".pdf"
            : cleaned;
    }
}
