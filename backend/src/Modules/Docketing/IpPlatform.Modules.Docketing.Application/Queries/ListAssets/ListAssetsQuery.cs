using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Application.Dtos;
using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Docketing.Application.Queries.ListAssets;

public sealed record ListAssetsQuery : IRequest<IReadOnlyList<IpAssetDto>>;

public sealed class ListAssetsQueryHandler(
    IRequestContext requestContext,
    IIpAssetRepository assetRepository,
    IDocketEventRepository docketEventRepository,
    IDocumentAttachmentRepository documentRepository)
    : IRequestHandler<ListAssetsQuery, IReadOnlyList<IpAssetDto>>
{
    public async Task<IReadOnlyList<IpAssetDto>> Handle(ListAssetsQuery query, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException(
                "MISSING_TENANT_ID",
                "Header 'X-Tenant-Id' is required to list portfolio assets.",
                httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.CompanyAdmin or Roles.IpManager or Roles.FinanceApprover or Roles.PlatformOps))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "A tenant-scoped user role is required to view portfolio assets.",
                httpStatusCode: 403);
        }

        var assets = await assetRepository.ListByTenantAsync(tenantId, ct);
        if (assets.Count == 0)
        {
            return [];
        }

        var assetIds = assets.Select(a => a.Id).ToList();
        var events = await docketEventRepository.ListByAssetIdsAsync(tenantId, assetIds, ct);
        var documents = await documentRepository.ListByOwnersAsync(tenantId, DocumentOwnerType.ASSET, assetIds, ct);

        var eventsByAsset = events
            .GroupBy(e => e.AssetId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<DocketEventDto>)g.OrderBy(e => e.Window.DueDate).Select(e => e.ToDto()).ToList());

        var docsByAsset = documents
            .GroupBy(d => d.OwnerId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<DocumentAttachmentDto>)g.OrderByDescending(d => d.UploadedAtUtc).Select(d => d.ToDto()).ToList());

        return assets
            .Select(a => a.ToDto(
                eventsByAsset.GetValueOrDefault(a.Id, []),
                docsByAsset.GetValueOrDefault(a.Id, [])))
            .ToList();
    }
}
