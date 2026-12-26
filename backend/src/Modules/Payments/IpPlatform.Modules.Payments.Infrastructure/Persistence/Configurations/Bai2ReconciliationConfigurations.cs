using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;

public sealed class Bai2StatementFileConfiguration : IEntityTypeConfiguration<Bai2StatementFile>
{
    public void Configure(EntityTypeBuilder<Bai2StatementFile> builder)
    {
        builder.ToTable("bai2_statement_files", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_bai2_files_record_count_positive", "record_count > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.SenderId).HasColumnName("sender_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.ReceiverId).HasColumnName("receiver_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.FileId).HasColumnName("file_id").HasMaxLength(64).IsRequired();
        builder.Property(x => x.AsOfDate).HasColumnName("as_of_date").IsRequired();
        builder.Property(x => x.FileSha256).HasColumnName("file_sha256").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.OpeningLedgerMinorUnits).HasColumnName("opening_ledger_minor_units").IsRequired();
        builder.Property(x => x.ClosingLedgerMinorUnits).HasColumnName("closing_ledger_minor_units").IsRequired();
        builder.Property(x => x.TotalCreditsMinorUnits).HasColumnName("total_credits_minor_units").IsRequired();
        builder.Property(x => x.TotalDebitsMinorUnits).HasColumnName("total_debits_minor_units").IsRequired();
        builder.Property(x => x.FileControlTotalMinorUnits).HasColumnName("file_control_total_minor_units").IsRequired();
        builder.Property(x => x.RecordCount).HasColumnName("record_count").IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        builder.Property(x => x.IngestedAtUtc).HasColumnName("ingested_at_utc").IsRequired();

        builder.HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(l => l.StatementFileId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_bai2_files_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.FileSha256 }).IsUnique().HasDatabaseName("ux_bai2_files_sha256");
        builder.HasIndex(x => new { x.TenantId, x.SenderId, x.FileId }).IsUnique().HasDatabaseName("ux_bai2_files_sender_file_id");
    }
}

public sealed class Bai2TransactionLineConfiguration : IEntityTypeConfiguration<Bai2TransactionLine>
{
    public void Configure(EntityTypeBuilder<Bai2TransactionLine> builder)
    {
        builder.ToTable("bai2_transaction_lines", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_bai2_lines_amount_non_negative", "amount_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.StatementFileId).HasColumnName("statement_file_id").IsRequired();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.AccountNumberMasked).HasColumnName("account_number_masked").HasMaxLength(32).IsRequired();
        builder.Property(x => x.TypeCode).HasColumnName("type_code").HasMaxLength(8).IsRequired();
        builder.Property(x => x.Direction).HasColumnName("direction").HasConversion<string>().HasMaxLength(16).IsRequired();

        builder.ComplexProperty(x => x.Amount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.BankReference).HasColumnName("bank_reference").HasMaxLength(80).IsRequired();
        builder.Property(x => x.CustomerReference).HasColumnName("customer_reference").HasMaxLength(120).IsRequired();
        builder.Property(x => x.RemittanceText).HasColumnName("remittance_text").HasMaxLength(500).IsRequired();
        builder.Property(x => x.MatchStatus).HasColumnName("match_status").HasConversion<string>().HasMaxLength(40).IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_bai2_lines_tenant_id");
        builder.HasIndex(x => new { x.StatementFileId, x.BankReference }).IsUnique().HasDatabaseName("ux_bai2_lines_file_bank_ref");
    }
}

public sealed class CashReconciliationMatchConfiguration : IEntityTypeConfiguration<CashReconciliationMatch>
{
    public void Configure(EntityTypeBuilder<CashReconciliationMatch> builder)
    {
        builder.ToTable("cash_reconciliation_matches", PaymentsDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id");
        builder.Property(x => x.PaymentInstructionId).HasColumnName("payment_instruction_id");
        builder.Property(x => x.Bai2LineId).HasColumnName("bai2_line_id").IsRequired();
        builder.Property(x => x.ReceiptDocumentId).HasColumnName("receipt_document_id");
        builder.Property(x => x.MatchMode).HasColumnName("match_mode").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ObligationMinorUnits).HasColumnName("obligation_minor_units").IsRequired();
        builder.Property(x => x.BankSettledMinorUnits).HasColumnName("bank_settled_minor_units").IsRequired();
        builder.Property(x => x.VarianceMinorUnits).HasColumnName("variance_minor_units").IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        builder.Property(x => x.ReconciledAtUtc).HasColumnName("reconciled_at_utc").IsRequired();

        builder.HasMany(x => x.VarianceLines)
            .WithOne()
            .HasForeignKey(v => v.CashReconciliationMatchId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.VarianceLines).UsePropertyAccessMode(PropertyAccessMode.Field);
        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_cash_recon_matches_tenant_id");
        builder.HasIndex(x => x.Bai2LineId).HasDatabaseName("ix_cash_recon_matches_bai2_line");
    }
}

public sealed class VarianceJournalLineConfiguration : IEntityTypeConfiguration<VarianceJournalLine>
{
    public void Configure(EntityTypeBuilder<VarianceJournalLine> builder)
    {
        builder.ToTable("variance_journal_lines", PaymentsDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.CashReconciliationMatchId).HasColumnName("cash_reconciliation_match_id").IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasMaxLength(64).IsRequired();
        builder.Property(x => x.VarianceMinorUnits).HasColumnName("variance_minor_units").IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        builder.Property(x => x.Explanation).HasColumnName("explanation").HasMaxLength(500).IsRequired();
        builder.Property(x => x.RecordedAtUtc).HasColumnName("recorded_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);
        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_variance_journal_tenant_id");
    }
}

public sealed class SuspenseLedgerEntryConfiguration : IEntityTypeConfiguration<SuspenseLedgerEntry>
{
    public void Configure(EntityTypeBuilder<SuspenseLedgerEntry> builder)
    {
        builder.ToTable("suspense_ledger_entries", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_suspense_amount_non_negative", "amount_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.Bai2LineId).HasColumnName("bai2_line_id").IsRequired();
        builder.Property(x => x.ExceptionTicketId).HasColumnName("exception_ticket_id");
        builder.Property(x => x.SuspenseType).HasColumnName("suspense_type").HasConversion<string>().HasMaxLength(40).IsRequired();

        builder.ComplexProperty(x => x.Amount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.Reason).HasColumnName("reason").HasMaxLength(500).IsRequired();
        builder.Property(x => x.ResolutionNotes).HasColumnName("resolution_notes").HasMaxLength(500);
        builder.Property(x => x.ResolvedByActorId).HasColumnName("resolved_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.ResolvedAtUtc).HasColumnName("resolved_at_utc");

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_suspense_entries_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.Status }).HasDatabaseName("ix_suspense_entries_tenant_status");
    }
}
