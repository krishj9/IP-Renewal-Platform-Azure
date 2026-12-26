using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Docketing.Infrastructure.Persistence;

public sealed class DocketingDbContext(
    DbContextOptions<DocketingDbContext> options,
    IRequestContext requestContext) : DbContext(options)
{
    public const string Schema = "docketing";

    private Guid? CurrentTenantId => requestContext.TenantId;

    public DbSet<IpAsset> IpAssets => Set<IpAsset>();
    public DbSet<DocketEvent> DocketEvents => Set<DocketEvent>();
    public DbSet<DocumentAttachment> DocumentAttachments => Set<DocumentAttachment>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.ApplyConfiguration(new IpAssetConfiguration());
        modelBuilder.ApplyConfiguration(new DocketEventConfiguration());
        modelBuilder.ApplyConfiguration(new DocumentAttachmentConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());

        // Fail-closed tenant isolation filters on all docketing tables.
        modelBuilder.Entity<IpAsset>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<DocketEvent>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<DocumentAttachment>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<OutboxMessage>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
    }
}
