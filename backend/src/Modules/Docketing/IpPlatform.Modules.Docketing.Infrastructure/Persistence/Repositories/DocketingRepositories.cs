using IpPlatform.Modules.Docketing.Application.Ports;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Docketing.Infrastructure.Persistence.Repositories;

public sealed class IpAssetRepository(DocketingDbContext dbContext) : IIpAssetRepository
{
    public async Task<IpAsset?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.IpAssets
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<bool> ExistsByOfficialNumberAsync(
        Guid tenantId,
        string jurisdictionCode,
        string officialNumber,
        CancellationToken ct = default)
    {
        var jurisdiction = JurisdictionCode.Create(jurisdictionCode);
        var normalizedNumber = officialNumber.Trim().ToUpperInvariant();

        return await dbContext.IpAssets
            .AsNoTracking()
            .AnyAsync(
                x => x.TenantId == tenantId &&
                     x.Jurisdiction == jurisdiction &&
                     x.OfficialNumber == normalizedNumber,
                ct);
    }

    public async Task<IReadOnlyList<IpAsset>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.IpAssets
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddAsync(IpAsset aggregate, CancellationToken ct = default)
    {
        await dbContext.IpAssets.AddAsync(aggregate, ct);
    }
}

public sealed class DocketEventRepository(DocketingDbContext dbContext) : IDocketEventRepository
{
    public async Task<DocketEvent?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.DocketEvents
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<DocketEvent>> ListByAssetIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> assetIds,
        CancellationToken ct = default)
    {
        if (assetIds.Count == 0)
        {
            return [];
        }

        return await dbContext.DocketEvents
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && assetIds.Contains(x.AssetId))
            .OrderBy(x => x.Window.DueDate)
            .ToListAsync(ct);
    }

    public async Task AddAsync(DocketEvent aggregate, CancellationToken ct = default)
    {
        await dbContext.DocketEvents.AddAsync(aggregate, ct);
    }

    public async Task AddRangeAsync(IEnumerable<DocketEvent> docketEvents, CancellationToken ct = default)
    {
        await dbContext.DocketEvents.AddRangeAsync(docketEvents, ct);
    }
}

public sealed class DocumentAttachmentRepository(DocketingDbContext dbContext) : IDocumentAttachmentRepository
{
    public async Task<DocumentAttachment?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.DocumentAttachments
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<DocumentAttachment>> ListByOwnersAsync(
        Guid tenantId,
        DocumentOwnerType ownerType,
        IReadOnlyCollection<Guid> ownerIds,
        CancellationToken ct = default)
    {
        if (ownerIds.Count == 0)
        {
            return [];
        }

        return await dbContext.DocumentAttachments
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && x.OwnerType == ownerType && ownerIds.Contains(x.OwnerId))
            .OrderByDescending(x => x.UploadedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddAsync(DocumentAttachment aggregate, CancellationToken ct = default)
    {
        await dbContext.DocumentAttachments.AddAsync(aggregate, ct);
    }
}
