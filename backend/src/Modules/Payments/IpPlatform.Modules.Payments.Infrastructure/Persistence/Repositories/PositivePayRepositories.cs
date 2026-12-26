using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;

public sealed class PositivePayIssueRepository(PaymentsDbContext dbContext) : IPositivePayIssueRepository
{
    public async Task<PositivePayIssueRecord?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
        await dbContext.PositivePayIssues.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);

    public async Task AddAsync(PositivePayIssueRecord aggregate, CancellationToken ct = default) =>
        await dbContext.PositivePayIssues.AddAsync(aggregate, ct);

    public async Task<IReadOnlyList<PositivePayIssueRecord>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext.PositivePayIssues
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.IssuedAtUtc)
            .ToListAsync(ct);

    public async Task<PositivePayIssueRecord?> GetBySerialAsync(Guid tenantId, string serialOrCompanyId, CancellationToken ct = default)
    {
        var normalized = serialOrCompanyId.Trim().ToUpperInvariant();
        return await dbContext.PositivePayIssues
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.SerialOrCompanyId == normalized, ct);
    }
}

public sealed class PositivePayExceptionRepository(PaymentsDbContext dbContext) : IPositivePayExceptionRepository
{
    public async Task<PositivePayException?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default) =>
        await dbContext.PositivePayExceptions.FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);

    public async Task AddAsync(PositivePayException aggregate, CancellationToken ct = default) =>
        await dbContext.PositivePayExceptions.AddAsync(aggregate, ct);

    public async Task<IReadOnlyList<PositivePayException>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default) =>
        await dbContext.PositivePayExceptions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.Status)
            .ThenBy(x => x.CutoffAtUtc)
            .ToListAsync(ct);

    public async Task<bool> ExistsByBankReferenceAsync(Guid tenantId, string bankItemReference, CancellationToken ct = default) =>
        await dbContext.PositivePayExceptions
            .AsNoTracking()
            .AnyAsync(x => x.TenantId == tenantId && x.BankItemReference == bankItemReference, ct);

    public async Task<IReadOnlyList<PositivePayException>> ListPendingPastAutoDefaultAsync(
        Guid tenantId,
        DateTimeOffset nowUtc,
        CancellationToken ct = default)
    {
        var thresholdCutoff = nowUtc + BankCutoffWindow.PreCutoffAutoReturnMargin;
        return await dbContext.PositivePayExceptions
            .Where(x => x.TenantId == tenantId &&
                        x.Status == PositivePayExceptionStatus.PENDING_DECISION &&
                        x.CutoffAtUtc <= thresholdCutoff)
            .OrderBy(x => x.CutoffAtUtc)
            .ToListAsync(ct);
    }
}
