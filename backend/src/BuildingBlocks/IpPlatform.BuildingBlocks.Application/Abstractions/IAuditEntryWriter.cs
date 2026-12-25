using System.Data.Common;
using IpPlatform.BuildingBlocks.Application.Models;

namespace IpPlatform.BuildingBlocks.Application.Abstractions;

/// <summary>
/// Cross-module contract implemented by OpsAudit.Infrastructure to persist insert-only
/// ops.audit_entries inside the caller's active database transaction.
/// </summary>
public interface IAuditEntryWriter
{
    Task WriteAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyCollection<AuditWriteRequest> entries,
        CancellationToken ct = default);
}
