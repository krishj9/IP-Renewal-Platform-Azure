using System.Data;
using System.Data.Common;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.Models;
using Npgsql;
using NpgsqlTypes;

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;

/// <summary>
/// Executes insert-only parameterized writes into ops.audit_entries enlisted
/// on the caller's active NpgsqlConnection / NpgsqlTransaction so domain writes,
/// outbox rows, and audit entries commit or roll back atomically.
/// </summary>
public sealed class SqlAuditEntryWriter : IAuditEntryWriter
{
    private const string InsertSql = """
        INSERT INTO ops.audit_entries
            (id, tenant_id, actor_id, actor_role, action, entity_type, entity_id,
             before_json, after_json, reason, correlation_id, occurred_at_utc)
        VALUES
            (@id, @tenant_id, @actor_id, @actor_role, @action, @entity_type, @entity_id,
             @before_json, @after_json, @reason, @correlation_id, @occurred_at_utc);
        """;

    public async Task WriteAsync(
        DbConnection connection,
        DbTransaction? transaction,
        IReadOnlyCollection<AuditWriteRequest> entries,
        CancellationToken ct = default)
    {
        if (entries.Count == 0)
        {
            return;
        }

        if (connection is not NpgsqlConnection npgsqlConnection)
        {
            throw new InvalidOperationException("SqlAuditEntryWriter requires an NpgsqlConnection.");
        }

        var shouldClose = false;
        if (npgsqlConnection.State != ConnectionState.Open)
        {
            await npgsqlConnection.OpenAsync(ct);
            shouldClose = true;
        }

        try
        {
            foreach (var entry in entries)
            {
                await using var cmd = npgsqlConnection.CreateCommand();
                cmd.CommandText = InsertSql;
                cmd.Transaction = transaction as NpgsqlTransaction;

                cmd.Parameters.Add(new NpgsqlParameter("id", NpgsqlDbType.Uuid) { Value = entry.Id });
                cmd.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = entry.TenantId });
                cmd.Parameters.Add(new NpgsqlParameter("actor_id", NpgsqlDbType.Varchar, 120) { Value = entry.ActorId });
                cmd.Parameters.Add(new NpgsqlParameter("actor_role", NpgsqlDbType.Varchar, 40) { Value = entry.ActorRole });
                cmd.Parameters.Add(new NpgsqlParameter("action", NpgsqlDbType.Varchar, 80) { Value = entry.Action });
                cmd.Parameters.Add(new NpgsqlParameter("entity_type", NpgsqlDbType.Varchar, 100) { Value = entry.EntityType });
                cmd.Parameters.Add(new NpgsqlParameter("entity_id", NpgsqlDbType.Varchar, 100) { Value = entry.EntityId });
                cmd.Parameters.Add(new NpgsqlParameter("before_json", NpgsqlDbType.Jsonb)
                {
                    Value = entry.BeforeJson is null ? DBNull.Value : entry.BeforeJson
                });
                cmd.Parameters.Add(new NpgsqlParameter("after_json", NpgsqlDbType.Jsonb) { Value = entry.AfterJson });
                cmd.Parameters.Add(new NpgsqlParameter("reason", NpgsqlDbType.Varchar, 500)
                {
                    Value = entry.Reason is null ? DBNull.Value : entry.Reason
                });
                cmd.Parameters.Add(new NpgsqlParameter("correlation_id", NpgsqlDbType.Varchar, 100) { Value = entry.CorrelationId });
                cmd.Parameters.Add(new NpgsqlParameter("occurred_at_utc", NpgsqlDbType.TimestampTz) { Value = entry.OccurredAtUtc });

                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        finally
        {
            if (shouldClose)
            {
                await npgsqlConnection.CloseAsync();
            }
        }
    }
}
