using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Domain.ValueObjects;

namespace IpPlatform.Modules.OpsAudit.Domain.Aggregates;

/// <summary>
/// Insert-only immutable audit entry. No mutator methods exist by design.
/// </summary>
public sealed class AuditEntry : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public ActorContext Actor { get; private set; } = null!;
    public string Action { get; private set; } = string.Empty;
    public string EntityType { get; private set; } = string.Empty;
    public string EntityId { get; private set; } = string.Empty;
    public string? BeforeJson { get; private set; }
    public string AfterJson { get; private set; } = string.Empty;
    public string? Reason { get; private set; }
    public string CorrelationId { get; private set; } = string.Empty;
    public DateTimeOffset OccurredAtUtc { get; private set; }

    private AuditEntry()
    {
    }

    private AuditEntry(
        Guid id,
        Guid tenantId,
        ActorContext actor,
        string action,
        string entityType,
        string entityId,
        string? beforeJson,
        string afterJson,
        string? reason,
        string correlationId,
        DateTimeOffset occurredAtUtc) : base(id)
    {
        TenantId = tenantId;
        Actor = actor;
        Action = action;
        EntityType = entityType;
        EntityId = entityId;
        BeforeJson = beforeJson;
        AfterJson = afterJson;
        Reason = reason;
        CorrelationId = correlationId;
        OccurredAtUtc = occurredAtUtc;
    }

    public static AuditEntry Record(
        Guid tenantId,
        ActorContext actor,
        string action,
        string entityType,
        string entityId,
        string? beforeJson,
        string afterJson,
        string? reason,
        string correlationId,
        DateTimeOffset occurredAtUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required on audit entries.");
        }

        ArgumentNullException.ThrowIfNull(actor);

        if (string.IsNullOrWhiteSpace(action))
        {
            throw new DomainException("INVALID_AUDIT_ACTION", "Audit action is required.");
        }

        if (string.IsNullOrWhiteSpace(entityType) || string.IsNullOrWhiteSpace(entityId))
        {
            throw new DomainException("INVALID_AUDIT_ENTITY", "Audit entity type and ID are required.");
        }

        if (string.IsNullOrWhiteSpace(afterJson))
        {
            throw new DomainException("INVALID_AUDIT_PAYLOAD", "Audit after_json payload is required.");
        }

        return new AuditEntry(
            Guid.CreateVersion7(),
            tenantId,
            actor,
            action.Trim(),
            entityType.Trim(),
            entityId.Trim(),
            beforeJson,
            afterJson,
            reason?.Trim(),
            string.IsNullOrWhiteSpace(correlationId) ? Guid.CreateVersion7().ToString("N") : correlationId.Trim(),
            occurredAtUtc);
    }
}
