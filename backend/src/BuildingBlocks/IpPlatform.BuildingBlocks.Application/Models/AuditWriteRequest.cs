namespace IpPlatform.BuildingBlocks.Application.Models;

public sealed record AuditWriteRequest(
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
