using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Repositories;

public sealed class RenewalOrderRepository(PaymentsDbContext dbContext) : IRenewalOrderRepository
{
    public async Task<RenewalOrder?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalOrders
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<RenewalOrder?> GetByDocketEventIdAsync(Guid docketEventId, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalOrders
            .FirstOrDefaultAsync(x => x.DocketEventId == docketEventId && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<RenewalOrder>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalOrders
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderBy(x => x.DueDate)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RenewalOrder>> ListApprovedByChannelAsync(
        Guid tenantId,
        PtoChannel channel,
        CancellationToken ct = default)
    {
        return await dbContext.RenewalOrders
            .Where(x => x.TenantId == tenantId && x.Channel == channel && x.Status == RenewalOrderStatus.APPROVED)
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddAsync(RenewalOrder aggregate, CancellationToken ct = default)
    {
        await dbContext.RenewalOrders.AddAsync(aggregate, ct);
    }
}

public sealed class PtoTransactionRepository(PaymentsDbContext dbContext) : IPtoTransactionRepository
{
    public async Task<PtoTransaction?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.PtoTransactions
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<PtoTransaction>> ListByOrderIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken ct = default)
    {
        if (orderIds.Count == 0)
        {
            return [];
        }

        return await dbContext.PtoTransactions
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId && orderIds.Contains(x.RenewalOrderId))
            .OrderBy(x => x.AttemptNumber)
            .ToListAsync(ct);
    }

    public async Task<PtoTransaction?> GetLatestByOrderIdAsync(Guid orderId, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.PtoTransactions
            .Where(x => x.TenantId == tenantId && x.RenewalOrderId == orderId)
            .OrderByDescending(x => x.AttemptNumber)
            .FirstOrDefaultAsync(ct);
    }

    public async Task AddAsync(PtoTransaction aggregate, CancellationToken ct = default)
    {
        await dbContext.PtoTransactions.AddAsync(aggregate, ct);
    }
}

public sealed class RenewalInvoiceRepository(PaymentsDbContext dbContext) : IRenewalInvoiceRepository
{
    public async Task<RenewalInvoice?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalInvoices
            .Include(x => x.LineItems)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<RenewalInvoice?> GetByOrderIdAsync(Guid orderId, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalInvoices
            .Include(x => x.LineItems)
            .FirstOrDefaultAsync(x => x.RenewalOrderId == orderId && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<RenewalInvoice>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.RenewalInvoices
            .AsNoTracking()
            .Include(x => x.LineItems)
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.IssuedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddAsync(RenewalInvoice aggregate, CancellationToken ct = default)
    {
        await dbContext.RenewalInvoices.AddAsync(aggregate, ct);
    }
}
