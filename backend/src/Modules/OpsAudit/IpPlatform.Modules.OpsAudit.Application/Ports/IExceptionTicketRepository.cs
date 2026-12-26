using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.OpsAudit.Domain.Aggregates;

namespace IpPlatform.Modules.OpsAudit.Application.Ports;

public interface IExceptionTicketRepository : IRepository<ExceptionTicket, Guid>
{
    Task<IReadOnlyList<ExceptionTicket>> ListByTenantAsync(
        Guid tenantId,
        string? status = null,
        CancellationToken ct = default);
}
