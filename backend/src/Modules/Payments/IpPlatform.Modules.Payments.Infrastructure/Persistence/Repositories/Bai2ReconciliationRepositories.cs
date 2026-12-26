using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;

public sealed class Bai2StatementRepository(PaymentsDbContext dbContext) : IBai2StatementRepository
{
    public async Task<Bai2StatementFile?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
        await dbContext.Bai2StatementFiles
            .Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);

    public async Task AddAsync(Bai2StatementFile aggregate, CancellationToken ct = default) =>
        await dbContext.Bai2StatementFiles.AddAsync(aggregate, ct);

    public async Task<bool> ExistsBySha256OrFileIdAsync(
        Guid tenantId,
        string fileSha256,
        string senderId,
        string fileId,
        CancellationToken ct = default)
    {
        return await dbContext.Bai2StatementFiles
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId &&
                           (x.FileSha256 == fileSha256 || (x.SenderId == senderId && x.FileId == fileId)), ct);
    }

    public async Task<IReadOnlyList<Bai2StatementFile>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext.Bai2StatementFiles
            .AsNoTracking()
            .Include(x => x.Lines)
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.IngestedAtUtc)
            .ToListAsync(ct);
}

public sealed class CashReconciliationRepository(PaymentsDbContext dbContext) : ICashReconciliationRepository
{
    public async Task<CashReconciliationMatch?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
        await dbContext.CashReconciliationMatches
            .Include(x => x.VarianceLines)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);

    public async Task AddAsync(CashReconciliationMatch aggregate, CancellationToken ct = default) =>
        await dbContext.CashReconciliationMatches.AddAsync(aggregate, ct);

    public async Task<IReadOnlyList<CashReconciliationMatch>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext.CashReconciliationMatches
            .AsNoTracking()
            .Include(x => x.VarianceLines)
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.ReconciledAtUtc)
            .ToListAsync(ct);
}

public sealed class SuspenseLedgerRepository(PaymentsDbContext dbContext) : ISuspenseLedgerRepository
{
    public async Task<SuspenseLedgerEntry?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
        await dbContext.SuspenseLedgerEntries.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);

    public async Task AddAsync(SuspenseLedgerEntry aggregate, CancellationToken ct = default) =>
        await dbContext.SuspenseLedgerEntries.AddAsync(aggregate, ct);

    public async Task<IReadOnlyList<SuspenseLedgerEntry>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext.SuspenseLedgerEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.Status)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
}
