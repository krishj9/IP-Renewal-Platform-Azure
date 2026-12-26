using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;

namespace IpPlatform.Modules.Docketing.Application.Ports;

public interface IIpAssetRepository : IRepository<IpAsset, Guid>
{
    Task<bool> ExistsByOfficialNumberAsync(
        Guid tenantId,
        string jurisdictionCode,
        string officialNumber,
        CancellationToken ct = default);

    Task<IReadOnlyList<IpAsset>> ListByTenantAsync(
        Guid tenantId,
        CancellationToken ct = default);
}

public interface IDocketEventRepository : IRepository<DocketEvent, Guid>
{
    Task<IReadOnlyList<DocketEvent>> ListByAssetIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken ct = default);

    Task AddRangeAsync(
        IEnumerable<DocketEvent> docketEvents,
        CancellationToken ct = default);
}

public interface IDocumentAttachmentRepository : IRepository<DocumentAttachment, Guid>
{
    Task<IReadOnlyList<DocumentAttachment>> ListByOwnersAsync(
        Guid tenantId,
        DocumentOwnerType ownerType,
        IReadOnlyCollection<Guid> ownerIds,
        CancellationToken ct = default);
}

public interface IDocketingUnitOfWork : IUnitOfWork, IOutboxWriter;
