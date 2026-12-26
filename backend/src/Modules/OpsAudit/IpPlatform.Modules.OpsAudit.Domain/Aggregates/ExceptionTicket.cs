using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Domain.Enums;
using IpPlatform.Modules.OpsAudit.Domain.ValueObjects;

namespace IpPlatform.Modules.OpsAudit.Domain.Aggregates;

public sealed class ExceptionTicket : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid RenewalOrderId { get; private set; }
    public Guid? PtoTransactionId { get; private set; }
    public string Channel { get; private set; } = string.Empty;
    public ExceptionCategory Category { get; private set; }
    public SlaPriority Priority { get; private set; }
    public DateOnly DueDate { get; private set; }
    public ExceptionStatus Status { get; private set; }
    public string Summary { get; private set; } = string.Empty;
    public string Detail { get; private set; } = string.Empty;
    public string? ResolutionAction { get; private set; }
    public string? ResolutionNotes { get; private set; }
    public string? ResolvedByActorId { get; private set; }
    public DateTimeOffset? ResolvedAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }

    private ExceptionTicket()
    {
    }

    private ExceptionTicket(
        Guid id,
        Guid tenantId,
        Guid renewalOrderId,
        Guid? ptoTransactionId,
        string channel,
        ExceptionCategory category,
        SlaPriority priority,
        DateOnly dueDate,
        string summary,
        string detail,
        DateTimeOffset createdAtUtc) : base(id)
    {
        TenantId = tenantId;
        RenewalOrderId = renewalOrderId;
        PtoTransactionId = ptoTransactionId;
        Channel = channel;
        Category = category;
        Priority = priority;
        DueDate = dueDate;
        Status = ExceptionStatus.OPEN;
        Summary = summary;
        Detail = detail;
        CreatedAtUtc = createdAtUtc;
    }

    public static ExceptionTicket Open(
        Guid tenantId,
        Guid renewalOrderId,
        Guid? ptoTransactionId,
        string channel,
        ExceptionCategory category,
        DateOnly dueDate,
        string summary,
        string detail,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required on exception tickets.");
        }

        if (renewalOrderId == Guid.Empty)
        {
            throw new DomainException("INVALID_RENEWAL_ORDER_ID", "Renewal order ID is required on exception tickets.");
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            throw new DomainException("INVALID_EXCEPTION_SUMMARY", "Exception summary is required.");
        }

        var asOf = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var priority = SlaPriorityCalculator.Calculate(dueDate, asOf);

        return new ExceptionTicket(
            Guid.CreateVersion7(),
            tenantId,
            renewalOrderId,
            ptoTransactionId,
            channel.Trim().ToUpperInvariant(),
            category,
            priority,
            dueDate,
            summary.Trim().Length > 250 ? summary.Trim()[..250] : summary.Trim(),
            string.IsNullOrWhiteSpace(detail)
                ? summary.Trim()
                : (detail.Trim().Length > 1000 ? detail.Trim()[..1000] : detail.Trim()),
            nowUtc);
    }

    public void Resolve(string action, string? notes, string actorId, DateTimeOffset nowUtc)
    {
        if (Status == ExceptionStatus.RESOLVED)
        {
            throw new DomainException(
                "EXCEPTION_ALREADY_RESOLVED",
                "Exception ticket has already been resolved.",
                httpStatusCode: 409);
        }

        if (string.IsNullOrWhiteSpace(action))
        {
            throw new DomainException("INVALID_RESOLUTION_ACTION", "Resolution action is required.");
        }

        if (string.IsNullOrWhiteSpace(actorId))
        {
            throw new DomainException("MISSING_ACTOR_ID", "Resolver actor ID is required.");
        }

        Status = ExceptionStatus.RESOLVED;
        ResolutionAction = action.Trim().ToUpperInvariant();
        ResolutionNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ResolvedByActorId = actorId.Trim();
        ResolvedAtUtc = nowUtc;
    }
}
