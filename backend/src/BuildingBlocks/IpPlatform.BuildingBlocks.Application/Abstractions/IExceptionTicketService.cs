namespace IpPlatform.BuildingBlocks.Application.Abstractions;

public sealed record CreateExceptionTicketRequest(
    Guid TenantId,
    Guid RenewalOrderId,
    Guid? PtoTransactionId,
    string Channel,
    string Category,
    DateOnly DueDate,
    string Summary,
    string Detail);

public sealed record ExceptionTicketSummary(
    Guid Id,
    Guid TenantId,
    Guid RenewalOrderId,
    Guid? PtoTransactionId,
    string Channel,
    string Category,
    string Priority,
    DateOnly DueDate,
    string Status,
    string Summary,
    string Detail,
    string? ResolutionAction,
    string? ResolutionNotes,
    string? ResolvedByActorId,
    DateTimeOffset? ResolvedAtUtc,
    DateTimeOffset CreatedAtUtc);

/// <summary>
/// Cross-module contract implemented by OpsAudit.Infrastructure so Payments can raise and
/// resolve ops.exception_tickets without referencing OpsAudit directly.
/// </summary>
public interface IExceptionTicketService
{
    Task<ExceptionTicketSummary> CreateAsync(CreateExceptionTicketRequest request, CancellationToken ct = default);
    Task<ExceptionTicketSummary?> GetByIdAsync(Guid ticketId, Guid tenantId, CancellationToken ct = default);
    Task<ExceptionTicketSummary> ResolveAsync(
        Guid ticketId,
        Guid tenantId,
        string resolutionAction,
        string? notes,
        string actorId,
        CancellationToken ct = default);
}
