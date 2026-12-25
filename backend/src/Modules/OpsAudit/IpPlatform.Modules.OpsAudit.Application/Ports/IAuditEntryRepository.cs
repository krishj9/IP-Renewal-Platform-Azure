using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.OpsAudit.Domain.Aggregates;

namespace IpPlatform.Modules.OpsAudit.Application.Ports;

public interface IAuditEntryRepository : IRepository<AuditEntry, Guid>
{
    Task<IReadOnlyList<AuditEntry>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
}
