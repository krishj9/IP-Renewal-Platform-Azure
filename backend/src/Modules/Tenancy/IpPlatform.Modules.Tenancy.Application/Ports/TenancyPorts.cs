using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;

namespace IpPlatform.Modules.Tenancy.Application.Ports;

public interface ITenantRepository : IRepository<Tenant, Guid>
{
    Task<bool> ExistsByLegalNameAsync(string legalName, CancellationToken ct = default);
}

public interface ISubscriptionRepository : IRepository<Subscription, Guid>
{
    Task<Subscription?> GetActiveByTenantAsync(Guid tenantId, CancellationToken ct = default);
}

public interface ISoftwareInvoiceRepository : IRepository<SoftwareInvoice, Guid>
{
    Task<IReadOnlyList<SoftwareInvoice>> ListByTenantAsync(
        Guid tenantId,
        string? invoiceType = null,
        CancellationToken ct = default);
}

public interface ITenancyUnitOfWork : IUnitOfWork, IOutboxWriter;
