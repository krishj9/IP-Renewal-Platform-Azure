using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence;

public sealed class PaymentsDbContext(
    DbContextOptions<PaymentsDbContext> options,
    IRequestContext requestContext) : DbContext(options)
{
    public const string Schema = "payments";

    private Guid? CurrentTenantId => requestContext.TenantId;

    public DbSet<RenewalOrder> RenewalOrders => Set<RenewalOrder>();
    public DbSet<PtoTransaction> PtoTransactions => Set<PtoTransaction>();
    public DbSet<RenewalInvoice> RenewalInvoices => Set<RenewalInvoice>();
    public DbSet<RenewalInvoiceLineItem> RenewalInvoiceLineItems => Set<RenewalInvoiceLineItem>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.ApplyConfiguration(new RenewalOrderConfiguration());
        modelBuilder.ApplyConfiguration(new PtoTransactionConfiguration());
        modelBuilder.ApplyConfiguration(new RenewalInvoiceConfiguration());
        modelBuilder.ApplyConfiguration(new RenewalInvoiceLineItemConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentsOutboxMessageConfiguration());

        // Fail-closed tenant isolation filters on all payments tables.
        modelBuilder.Entity<RenewalOrder>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PtoTransaction>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<RenewalInvoice>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<RenewalInvoiceLineItem>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<OutboxMessage>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
    }
}
