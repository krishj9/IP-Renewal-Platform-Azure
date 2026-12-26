using Microsoft.EntityFrameworkCore;
using MockBank.Domain.Entities;

namespace MockBank.Infrastructure.Persistence;

public sealed class MockBankDbContext(DbContextOptions<MockBankDbContext> options) : DbContext(options)
{
    public const string Schema = "mock_bank";

    public DbSet<VaultToken> VaultTokens => Set<VaultToken>();
    public DbSet<GatewayCharge> GatewayCharges => Set<GatewayCharge>();
    public DbSet<AchTransfer> AchTransfers => Set<AchTransfer>();
    public DbSet<InboundBatchRecord> InboundBatches => Set<InboundBatchRecord>();
    public DbSet<InboundBatchItem> InboundBatchItems => Set<InboundBatchItem>();
    public DbSet<PositivePayAuthorizedIssue> PositivePayIssues => Set<PositivePayAuthorizedIssue>();
    public DbSet<PositivePaySimulatedException> PositivePayExceptions => Set<PositivePaySimulatedException>();
    public DbSet<Bai2GeneratedStatement> Bai2Statements => Set<Bai2GeneratedStatement>();
    public DbSet<OutboundWebhookDelivery> OutboundWebhooks => Set<OutboundWebhookDelivery>();
    public DbSet<SimulationSetting> SimulationSettings => Set<SimulationSetting>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var isSqlite = Database.ProviderName?.Contains("Sqlite", StringComparison.OrdinalIgnoreCase) == true;
        if (!isSqlite)
        {
            modelBuilder.HasDefaultSchema(Schema);
        }

        modelBuilder.Entity<VaultToken>(e =>
        {
            e.ToTable("vault_tokens");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.Token).IsUnique();
            e.Property(x => x.Token).HasMaxLength(64).IsRequired();
            e.Property(x => x.InstrumentType).HasMaxLength(16).IsRequired();
            e.Property(x => x.BrandOrBank).HasMaxLength(128).IsRequired();
            e.Property(x => x.Last4).HasMaxLength(4).IsRequired();
            e.Property(x => x.RoutingLast4).HasMaxLength(4);
            e.Property(x => x.VerificationStatus).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<GatewayCharge>(e =>
        {
            e.ToTable("gateway_charges");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.ExternalChargeId).IsUnique();
            e.Property(x => x.ExternalChargeId).HasMaxLength(64).IsRequired();
            e.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
            e.Property(x => x.Token).HasMaxLength(64).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.Property(x => x.BehaviorApplied).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<AchTransfer>(e =>
        {
            e.ToTable("ach_transfers");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.ExternalTransferId).IsUnique();
            e.Property(x => x.ExternalTransferId).HasMaxLength(64).IsRequired();
            e.Property(x => x.IdempotencyKey).HasMaxLength(128).IsRequired();
            e.Property(x => x.BankAccountToken).HasMaxLength(64).IsRequired();
            e.Property(x => x.Direction).HasMaxLength(16).IsRequired();
            e.Property(x => x.SecCode).HasMaxLength(8).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.TraceNumber).HasMaxLength(20).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
            e.Property(x => x.BehaviorApplied).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<InboundBatchRecord>(e =>
        {
            e.ToTable("inbound_batch_records");
            e.HasKey(x => x.Id);
            e.HasIndex(x => new { x.BatchNumber, x.PlaintextSha256 }).IsUnique();
            e.Property(x => x.BatchNumber).HasMaxLength(64).IsRequired();
            e.Property(x => x.Rail).HasMaxLength(24).IsRequired();
            e.Property(x => x.SourceFileName).HasMaxLength(256).IsRequired();
            e.Property(x => x.PlaintextSha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.CiphertextSha256).HasMaxLength(64).IsRequired();
            e.Property(x => x.ValidationStatus).HasMaxLength(32).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.HasMany(x => x.Items)
                .WithOne()
                .HasForeignKey(i => i.BatchRecordId)
                .OnDelete(DeleteBehavior.Cascade);
            e.Navigation(x => x.Items).UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<InboundBatchItem>(e =>
        {
            e.ToTable("inbound_batch_items");
            e.HasKey(x => x.Id);
            e.Property(x => x.TraceOrReference).HasMaxLength(128).IsRequired();
            e.Property(x => x.CustomerReference).HasMaxLength(128).IsRequired();
            e.Property(x => x.PayeeName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Disposition).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<PositivePayAuthorizedIssue>(e =>
        {
            e.ToTable("positive_pay_issues");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.SerialOrCompanyId);
            e.Property(x => x.BatchId).HasMaxLength(64).IsRequired();
            e.Property(x => x.InstrumentKind).HasMaxLength(24).IsRequired();
            e.Property(x => x.SerialOrCompanyId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
        });

        modelBuilder.Entity<PositivePaySimulatedException>(e =>
        {
            e.ToTable("positive_pay_exceptions");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.BankItemReference).IsUnique();
            e.Property(x => x.BankItemReference).HasMaxLength(64).IsRequired();
            e.Property(x => x.InstrumentKind).HasMaxLength(24).IsRequired();
            e.Property(x => x.PresentedSerialOrCompanyId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.Status).HasMaxLength(32).IsRequired();
        });

        modelBuilder.Entity<Bai2GeneratedStatement>(e =>
        {
            e.ToTable("bai2_statements");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.FileSha256).IsUnique();
            e.Property(x => x.FileId).HasMaxLength(64).IsRequired();
            e.Property(x => x.FileName).HasMaxLength(128).IsRequired();
            e.Property(x => x.Currency).HasMaxLength(3).IsRequired();
            e.Property(x => x.FileSha256).HasMaxLength(64).IsRequired();
        });

        modelBuilder.Entity<OutboundWebhookDelivery>(e =>
        {
            e.ToTable("outbound_webhook_deliveries");
            e.HasKey(x => x.Id);
            e.HasIndex(x => x.EventId).IsUnique();
            e.Property(x => x.EventId).HasMaxLength(64).IsRequired();
            e.Property(x => x.Provider).HasMaxLength(16).IsRequired();
            e.Property(x => x.EventType).HasMaxLength(64).IsRequired();
            e.Property(x => x.TargetPath).HasMaxLength(128).IsRequired();
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();
        });

        modelBuilder.Entity<SimulationSetting>(e =>
        {
            e.ToTable("simulation_settings");
            e.HasKey(x => x.ScopeKey);
            e.Property(x => x.ScopeKey).HasMaxLength(32).IsRequired();
            e.Property(x => x.Mode).HasMaxLength(32).IsRequired();
        });
    }
}
