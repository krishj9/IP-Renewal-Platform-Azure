using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;

public sealed class DisbursementBatchRepository(PaymentsDbContext dbContext)
    : IDisbursementBatchRepository
{
    public async Task<DisbursementBatch?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.DisbursementBatches
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task AddAsync(DisbursementBatch aggregate, CancellationToken ct = default)
    {
        await dbContext.DisbursementBatches.AddAsync(aggregate, ct);
    }

    public async Task<IReadOnlyList<DisbursementBatch>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.DisbursementBatches
            .AsNoTracking()
            .Include(x => x.Items)
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<int> CountForDateAsync(
        Guid tenantId,
        DisbursementBatchRail rail,
        DateOnly fileDate,
        CancellationToken ct = default)
    {
        return await dbContext.DisbursementBatches
            .AsNoTracking()
            .CountAsync(x => x.TenantId == tenantId && x.Rail == rail && x.FileDate == fileDate, ct);
    }

    public async Task<DisbursementBatch?> GetByBatchNumberAsync(
        string batchNumber,
        Guid tenantId,
        CancellationToken ct = default)
    {
        return await dbContext.DisbursementBatches
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.BatchNumber == batchNumber, ct);
    }

    public async Task<DisbursementBatch?> GetByTraceOrIdempotencyKeyAsync(string key, CancellationToken ct = default)
    {
        var item = await dbContext.DisbursementBatchItems
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.TraceNumber == key || i.IdempotencyKey == key, ct);

        if (item is null)
        {
            return null;
        }

        return await dbContext.DisbursementBatches
            .Include(x => x.Items)
            .FirstOrDefaultAsync(x => x.Id == item.BatchId && x.TenantId == item.TenantId, ct);
    }
}
