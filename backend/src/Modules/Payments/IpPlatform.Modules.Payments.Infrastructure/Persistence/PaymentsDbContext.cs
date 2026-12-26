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
    public DbSet<TenantPaymentInstrument> TenantPaymentInstruments => Set<TenantPaymentInstrument>();
    public DbSet<PaymentInstruction> PaymentInstructions => Set<PaymentInstruction>();
    public DbSet<PaymentRailAttempt> PaymentRailAttempts => Set<PaymentRailAttempt>();
    public DbSet<InboundWebhookEvent> InboundWebhookEvents => Set<InboundWebhookEvent>();
    public DbSet<DisbursementBatch> DisbursementBatches => Set<DisbursementBatch>();
    public DbSet<DisbursementBatchItem> DisbursementBatchItems => Set<DisbursementBatchItem>();
    public DbSet<PositivePayIssueRecord> PositivePayIssues => Set<PositivePayIssueRecord>();
    public DbSet<PositivePayException> PositivePayExceptions => Set<PositivePayException>();
    public DbSet<Bai2StatementFile> Bai2StatementFiles => Set<Bai2StatementFile>();
    public DbSet<Bai2TransactionLine> Bai2TransactionLines => Set<Bai2TransactionLine>();
    public DbSet<CashReconciliationMatch> CashReconciliationMatches => Set<CashReconciliationMatch>();
    public DbSet<VarianceJournalLine> VarianceJournalLines => Set<VarianceJournalLine>();
    public DbSet<SuspenseLedgerEntry> SuspenseLedgerEntries => Set<SuspenseLedgerEntry>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.ApplyConfiguration(new RenewalOrderConfiguration());
        modelBuilder.ApplyConfiguration(new PtoTransactionConfiguration());
        modelBuilder.ApplyConfiguration(new RenewalInvoiceConfiguration());
        modelBuilder.ApplyConfiguration(new RenewalInvoiceLineItemConfiguration());
        modelBuilder.ApplyConfiguration(new TenantPaymentInstrumentConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentInstructionConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentRailAttemptConfiguration());
        modelBuilder.ApplyConfiguration(new InboundWebhookEventConfiguration());
        modelBuilder.ApplyConfiguration(new DisbursementBatchConfiguration());
        modelBuilder.ApplyConfiguration(new DisbursementBatchItemConfiguration());
        modelBuilder.ApplyConfiguration(new PositivePayIssueRecordConfiguration());
        modelBuilder.ApplyConfiguration(new PositivePayExceptionConfiguration());
        modelBuilder.ApplyConfiguration(new Bai2StatementFileConfiguration());
        modelBuilder.ApplyConfiguration(new Bai2TransactionLineConfiguration());
        modelBuilder.ApplyConfiguration(new CashReconciliationMatchConfiguration());
        modelBuilder.ApplyConfiguration(new VarianceJournalLineConfiguration());
        modelBuilder.ApplyConfiguration(new SuspenseLedgerEntryConfiguration());
        modelBuilder.ApplyConfiguration(new PaymentsOutboxMessageConfiguration());

        // Fail-closed tenant isolation filters on all tenant-owned payments tables.
        modelBuilder.Entity<RenewalOrder>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PtoTransaction>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<RenewalInvoice>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<RenewalInvoiceLineItem>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<TenantPaymentInstrument>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PaymentInstruction>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PaymentRailAttempt>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<DisbursementBatch>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<DisbursementBatchItem>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PositivePayIssueRecord>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<PositivePayException>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<Bai2StatementFile>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<Bai2TransactionLine>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<CashReconciliationMatch>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<VarianceJournalLine>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<SuspenseLedgerEntry>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
        modelBuilder.Entity<OutboxMessage>()
            .HasQueryFilter(x => CurrentTenantId != null && x.TenantId == CurrentTenantId);
    }
}
