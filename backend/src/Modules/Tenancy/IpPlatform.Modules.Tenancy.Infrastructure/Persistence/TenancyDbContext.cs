using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Domain.Entities;
using IpPlatform.Modules.Tenancy.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence;

public sealed class TenancyDbContext(
    DbContextOptions<TenancyDbContext> options,
    IRequestContext requestContext) : DbContext(options)
{
    public const string Schema = "tenancy";

    private Guid? CurrentTenantId => requestContext.TenantId;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SoftwareInvoice> SoftwareInvoices => Set<SoftwareInvoice>();
    public DbSet<InvoiceLineItem> InvoiceLineItems => Set<InvoiceLineItem>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.ApplyConfiguration(new TenantConfiguration());
        modelBuilder.ApplyConfiguration(new SubscriptionConfiguration());
        modelBuilder.ApplyConfiguration(new SoftwareInvoiceConfiguration());
        modelBuilder.ApplyConfiguration(new InvoiceLineItemConfiguration());
        modelBuilder.ApplyConfiguration(new OutboxMessageConfiguration());

        // Fail-closed tenant isolation filters on all tenant-owned tables.
        modelBuilder.Entity<Subscription>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<SoftwareInvoice>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<InvoiceLineItem>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<OutboxMessage>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
    }
}
