using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.OpsAudit.Domain.Aggregates;
using IpPlatform.Modules.OpsAudit.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;

public sealed class ExceptionTicketConfiguration : IEntityTypeConfiguration<ExceptionTicket>
{
    public void Configure(EntityTypeBuilder<ExceptionTicket> builder)
    {
        builder.ToTable("exception_tickets", OpsAuditDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id").IsRequired();
        builder.Property(x => x.PtoTransactionId).HasColumnName("pto_transaction_id");
        builder.Property(x => x.Channel).HasColumnName("channel").HasMaxLength(24).IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.Priority).HasColumnName("priority").HasConversion<string>().HasMaxLength(16).IsRequired();
        builder.Property(x => x.DueDate).HasColumnName("due_date").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.Summary).HasColumnName("summary").HasMaxLength(250).IsRequired();
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.ResolutionAction).HasColumnName("resolution_action").HasMaxLength(40);
        builder.Property(x => x.ResolutionNotes).HasColumnName("resolution_notes").HasMaxLength(500);
        builder.Property(x => x.ResolvedByActorId).HasColumnName("resolved_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.ResolvedAtUtc).HasColumnName("resolved_at_utc");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_exception_tickets_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.Status, x.DueDate })
            .HasDatabaseName("ix_exception_tickets_tenant_status_due");
    }
}

public sealed class ExceptionTicketRepository(OpsAuditDbContext dbContext)
    : IpPlatform.Modules.OpsAudit.Application.Ports.IExceptionTicketRepository
{
    public async Task<ExceptionTicket?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.ExceptionTickets
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task AddAsync(ExceptionTicket aggregate, CancellationToken ct = default)
    {
        await dbContext.ExceptionTickets.AddAsync(aggregate, ct);
    }

    public async Task<IReadOnlyList<ExceptionTicket>> ListByTenantAsync(
        Guid tenantId,
        string? status = null,
        CancellationToken ct = default)
    {
        var query = dbContext.ExceptionTickets
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId);

        if (!string.IsNullOrWhiteSpace(status) &&
            Enum.TryParse<ExceptionStatus>(status.Trim(), ignoreCase: true, out var parsed))
        {
            query = query.Where(x => x.Status == parsed);
        }

        var items = await query.ToListAsync(ct);

        return items
            .OrderBy(x => x.Status)
            .ThenBy(x => x.Priority)
            .ThenBy(x => x.DueDate)
            .ThenByDescending(x => x.CreatedAtUtc)
            .ToList();
    }
}

public sealed class ExceptionTicketService(OpsAuditDbContext dbContext) : IExceptionTicketService
{
    public async Task<ExceptionTicketSummary> CreateAsync(CreateExceptionTicketRequest request, CancellationToken ct = default)
    {
        if (!Enum.TryParse<ExceptionCategory>(request.Category, ignoreCase: true, out var category))
        {
            category = ExceptionCategory.HTTP_ERROR;
        }

        var ticket = ExceptionTicket.Open(
            request.TenantId,
            request.RenewalOrderId,
            request.PtoTransactionId,
            request.Channel,
            category,
            request.DueDate,
            request.Summary,
            request.Detail,
            DateTimeOffset.UtcNow);

        await dbContext.ExceptionTickets.AddAsync(ticket, ct);
        await dbContext.SaveChangesAsync(ct);

        return ToSummary(ticket);
    }

    public async Task<ExceptionTicketSummary?> GetByIdAsync(Guid ticketId, Guid tenantId, CancellationToken ct = default)
    {
        var ticket = await dbContext.ExceptionTickets
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == ticketId && x.TenantId == tenantId, ct);

        return ticket is null ? null : ToSummary(ticket);
    }

    public async Task<ExceptionTicketSummary> ResolveAsync(
        Guid ticketId,
        Guid tenantId,
        string resolutionAction,
        string? notes,
        string actorId,
        CancellationToken ct = default)
    {
        var ticket = await dbContext.ExceptionTickets
            .FirstOrDefaultAsync(x => x.Id == ticketId && x.TenantId == tenantId, ct);

        if (ticket is null)
        {
            throw new DomainException(
                "EXCEPTION_TICKET_NOT_FOUND",
                "Exception ticket was not found for this tenant.",
                httpStatusCode: 404);
        }

        ticket.Resolve(resolutionAction, notes, actorId, DateTimeOffset.UtcNow);
        await dbContext.SaveChangesAsync(ct);

        return ToSummary(ticket);
    }

    private static ExceptionTicketSummary ToSummary(ExceptionTicket t) => new(
        t.Id,
        t.TenantId,
        t.RenewalOrderId,
        t.PtoTransactionId,
        t.Channel,
        t.Category.ToString(),
        t.Priority.ToString(),
        t.DueDate,
        t.Status.ToString(),
        t.Summary,
        t.Detail,
        t.ResolutionAction,
        t.ResolutionNotes,
        t.ResolvedByActorId,
        t.ResolvedAtUtc,
        t.CreatedAtUtc);
}
