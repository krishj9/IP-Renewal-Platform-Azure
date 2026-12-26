using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Application.Ports;

public interface IRenewalOrderRepository : IRepository<RenewalOrder, Guid>
{
    Task<RenewalOrder?> GetByDocketEventIdAsync(Guid docketEventId, Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<RenewalOrder>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<RenewalOrder>> ListApprovedByChannelAsync(Guid tenantId, PtoChannel channel, CancellationToken ct = default);
}

public interface IPtoTransactionRepository : IRepository<PtoTransaction, Guid>
{
    Task<IReadOnlyList<PtoTransaction>> ListByOrderIdsAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> orderIds,
        CancellationToken ct = default);

    Task<PtoTransaction?> GetLatestByOrderIdAsync(Guid orderId, Guid tenantId, CancellationToken ct = default);
}

public interface IRenewalInvoiceRepository : IRepository<RenewalInvoice, Guid>
{
    Task<RenewalInvoice?> GetByOrderIdAsync(Guid orderId, Guid tenantId, CancellationToken ct = default);
    Task<IReadOnlyList<RenewalInvoice>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
}

public interface IPaymentsUnitOfWork : IUnitOfWork, IOutboxWriter;
