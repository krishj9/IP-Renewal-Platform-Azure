using IpPlatform.Modules.Tenancy.Application.Ports;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence.Repositories;

public sealed class TenantRepository(TenancyDbContext dbContext) : ITenantRepository
{
    public async Task<Tenant?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        if (id != tenantId)
        {
            return null;
        }

        return await dbContext.Tenants
            .FirstOrDefaultAsync(x => x.Id == tenantId, ct);
    }

    public async Task<bool> ExistsByLegalNameAsync(string legalName, CancellationToken ct = default)
    {
        var normalized = legalName.Trim().ToLowerInvariant();
        return await dbContext.Tenants
            .AsNoTracking()
            .AnyAsync(x => x.LegalName.ToLower() == normalized, ct);
    }

    public async Task AddAsync(Tenant aggregate, CancellationToken ct = default)
    {
        await dbContext.Tenants.AddAsync(aggregate, ct);
    }
}

public sealed class SubscriptionRepository(TenancyDbContext dbContext) : ISubscriptionRepository
{
    public async Task<Subscription?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.Subscriptions
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<Subscription?> GetActiveByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.Subscriptions
            .FirstOrDefaultAsync(x => x.TenantId == tenantId && x.Status == SubscriptionStatus.ACTIVE, ct);
    }

    public async Task AddAsync(Subscription aggregate, CancellationToken ct = default)
    {
        await dbContext.Subscriptions.AddAsync(aggregate, ct);
    }
}

public sealed class SoftwareInvoiceRepository(TenancyDbContext dbContext) : ISoftwareInvoiceRepository
{
    public async Task<SoftwareInvoice?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.SoftwareInvoices
            .Include(x => x.LineItems)
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task<IReadOnlyList<SoftwareInvoice>> ListByTenantAsync(
        Guid tenantId,
        string? invoiceType = null,
        CancellationToken ct = default)
    {
        var query = dbContext.SoftwareInvoices
            .AsNoTracking()
            .Include(x => x.LineItems)
            .Where(x => x.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(invoiceType) &&
            Enum.TryParse<InvoiceType>(invoiceType, ignoreCase: true, out var parsedType))
        {
            query = query.Where(x => x.InvoiceType == parsedType);
        }

        return await query
            .OrderByDescending(x => x.IssuedAtUtc)
            .ToListAsync(ct);
    }

    public async Task AddAsync(SoftwareInvoice aggregate, CancellationToken ct = default)
    {
        await dbContext.SoftwareInvoices.AddAsync(aggregate, ct);
    }
}
