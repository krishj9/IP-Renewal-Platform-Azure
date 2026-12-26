using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.Payments.Domain.Aggregates;

namespace IpPlatform.Modules.Payments.Application.Ports;

public interface IBai2StatementParser
{
    Bai2StatementFile ParseAndValidate(Guid tenantId, string rawBai2Content, string fileSha256, DateTimeOffset nowUtc);
}

public interface IBai2StatementRepository : IRepository<Bai2StatementFile, Guid>
{
    Task<bool> ExistsBySha256OrFileIdAsync(Guid tenantId, string fileSha256, string senderId, string fileId, CancellationToken ct = default);
    Task<IReadOnlyList<Bai2StatementFile>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
}

public interface ICashReconciliationRepository : IRepository<CashReconciliationMatch, Guid>
{
    Task<IReadOnlyList<CashReconciliationMatch>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
}

public interface ISuspenseLedgerRepository : IRepository<SuspenseLedgerEntry, Guid>
{
    Task<IReadOnlyList<SuspenseLedgerEntry>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
}
