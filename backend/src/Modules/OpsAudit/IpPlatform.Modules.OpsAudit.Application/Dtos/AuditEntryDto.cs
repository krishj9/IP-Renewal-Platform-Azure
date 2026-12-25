namespace IpPlatform.Modules.OpsAudit.Application.Dtos;

public sealed record AuditEntryDto(
    Guid Id,
    Guid TenantId,
    string ActorId,
    string ActorRole,
    string Action,
    string EntityType,
    string EntityId,
    string? BeforeJson,
    string AfterJson,
    string? Reason,
    string CorrelationId,
    DateTimeOffset OccurredAtUtc);
