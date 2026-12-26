using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Domain.Aggregates;

namespace IpPlatform.Modules.Docketing.Application;

internal static class DocketingMappings
{
    public static DocketEventDto ToDto(this DocketEvent e) => new(
        e.Id,
        e.AssetId,
        e.EventType.ToString(),
        e.WindowLabel,
        e.Window.WindowOpenDate,
        e.Window.RawDueDate,
        e.Window.DueDate,
        e.Window.GraceEndDate,
        e.RuleVersion.Value,
        e.VerificationStatus.ToString(),
        e.VerifiedByActorId,
        e.VerifiedAtUtc,
        e.CreatedAtUtc);

    public static DocumentAttachmentDto ToDto(this DocumentAttachment d) => new(
        d.Id,
        d.TenantId,
        d.OwnerType.ToString(),
        d.OwnerId,
        d.FileName,
        d.ContentType,
        d.FileSizeBytes,
        d.BlobUri,
        d.Sha256Hash,
        d.UploadedByActorId,
        d.UploadedAtUtc);

    public static IpAssetDto ToDto(
        this IpAsset asset,
        IReadOnlyList<DocketEventDto> events,
        IReadOnlyList<DocumentAttachmentDto> documents) => new(
        asset.Id,
        asset.TenantId,
        asset.AssetType.ToString(),
        asset.Jurisdiction.Value,
        asset.Title,
        asset.OfficialNumber,
        asset.FilingDate,
        asset.GrantDate,
        asset.Status.ToString(),
        asset.CreatedAtUtc,
        events,
        documents);
}
