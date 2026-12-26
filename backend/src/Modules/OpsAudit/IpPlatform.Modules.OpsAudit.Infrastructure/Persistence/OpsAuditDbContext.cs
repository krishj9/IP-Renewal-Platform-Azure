using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.Modules.OpsAudit.Domain.Aggregates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence;

public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_entries", "ops");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Action).HasColumnName("action").HasMaxLength(80).IsRequired();
        builder.Property(x => x.EntityType).HasColumnName("entity_type").HasMaxLength(100).IsRequired();
        builder.Property(x => x.EntityId).HasColumnName("entity_id").HasMaxLength(100).IsRequired();
        builder.Property(x => x.BeforeJson).HasColumnName("before_json").HasColumnType("jsonb");
        builder.Property(x => x.AfterJson).HasColumnName("after_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500);
        builder.Property(x => x.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100).IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.ComplexProperty(x => x.Actor, actor =>
        {
            actor.Property(a => a.ActorId).HasColumnName("actor_id").HasMaxLength(120).IsRequired();
            actor.Property(a => a.Role).HasColumnName("actor_role").HasMaxLength(40).IsRequired();
        });

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_audit_entries_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.OccurredAtUtc })
            .IsDescending(false, true)
            .HasDatabaseName("ix_audit_entries_tenant_occurred");
    }
}

public sealed class OpsAuditDbContext(DbContextOptions<OpsAuditDbContext> options) : DbContext(options)
{
    public const string Schema = "ops";

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<ExceptionTicket> ExceptionTickets => Set<ExceptionTicket>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfiguration(new AuditEntryConfiguration());
        modelBuilder.ApplyConfiguration(new ExceptionTicketConfiguration());
    }
}

public sealed class AuditEntryRepository(OpsAuditDbContext dbContext)
    : IpPlatform.Modules.OpsAudit.Application.Ports.IAuditEntryRepository
{
    public async Task<AuditEntry?> GetByIdAsync(Guid id, Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.AuditEntries
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == id && x.TenantId == tenantId, ct);
    }

    public async Task AddAsync(AuditEntry aggregate, CancellationToken ct = default)
    {
        await dbContext.AuditEntries.AddAsync(aggregate, ct);
    }

    public async Task<IReadOnlyList<AuditEntry>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default)
    {
        return await dbContext.AuditEntries
            .AsNoTracking()
            .Where(x => x.TenantId == tenantId)
            .OrderByDescending(x => x.OccurredAtUtc)
            .ToListAsync(ct);
    }
}
