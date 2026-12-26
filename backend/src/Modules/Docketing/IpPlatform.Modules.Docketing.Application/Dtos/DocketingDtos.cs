namespace IpPlatform.Modules.Docketing.Application.Dtos;

public sealed record DocketEventDto(
    Guid Id,
    Guid AssetId,
    string EventType,
    string WindowLabel,
    DateOnly WindowOpenDate,
    DateOnly RawDueDate,
    DateOnly DueDate,
    DateOnly GraceEndDate,
    string RuleVersion,
    string VerificationStatus,
    string? VerifiedByActorId,
    DateTimeOffset? VerifiedAtUtc,
    DateTimeOffset CreatedAtUtc);

public sealed record DocumentAttachmentDto(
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

public sealed record IpAssetDto(
    Guid Id,
    Guid TenantId,
    string AssetType,
    string JurisdictionCode,
    string Title,
    string OfficialNumber,
    DateOnly? FilingDate,
    DateOnly GrantDate,
    string Status,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<DocketEventDto> DocketEvents,
    IReadOnlyList<DocumentAttachmentDto> Documents);

public sealed record CreateAssetResultDto(
    IpAssetDto Asset);

public sealed record VerifyDocketEventResultDto(
    DocketEventDto DocketEvent,
    Guid OutboxMessageId);

public sealed record DownloadDocumentResultDto(
    Stream Content,
    string FileName,
    string ContentType,
    string Sha256Hash,
    long FileSizeBytes);
