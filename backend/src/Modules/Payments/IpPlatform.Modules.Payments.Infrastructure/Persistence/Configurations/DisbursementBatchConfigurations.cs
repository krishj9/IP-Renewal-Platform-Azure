using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;

public sealed class DisbursementBatchConfiguration : IEntityTypeConfiguration<DisbursementBatch>
{
    public void Configure(EntityTypeBuilder<DisbursementBatch> builder)
    {
        builder.ToTable("disbursement_batches", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_disbursement_batches_record_count_positive", "record_count > 0");
            t.HasCheckConstraint("ck_disbursement_batches_totals_non_negative", "total_debit_minor_units >= 0 AND total_credit_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.BatchNumber).HasColumnName("batch_number").HasMaxLength(64).IsRequired();
        builder.Property(x => x.Rail).HasColumnName("rail").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.SecCode).HasColumnName("sec_code").HasMaxLength(8);
        builder.Property(x => x.FileDate).HasColumnName("file_date").IsRequired();
        builder.Property(x => x.FileIdModifier).HasColumnName("file_id_modifier").HasColumnType("char(1)").IsRequired();
        builder.Property(x => x.EncryptedFileName).HasColumnName("encrypted_file_name").HasMaxLength(255).IsRequired();
        builder.Property(x => x.PlaintextSha256).HasColumnName("plaintext_sha256").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.CiphertextSha256).HasColumnName("ciphertext_sha256").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.RecipientPgpFingerprint).HasColumnName("recipient_pgp_fingerprint").HasMaxLength(64);
        builder.Property(x => x.RecordCount).HasColumnName("record_count").IsRequired();
        builder.Property(x => x.EntryHash).HasColumnName("entry_hash").HasMaxLength(64);
        builder.Property(x => x.TotalDebitMinorUnits).HasColumnName("total_debit_minor_units").IsRequired();
        builder.Property(x => x.TotalCreditMinorUnits).HasColumnName("total_credit_minor_units").IsRequired();
        builder.Property(x => x.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.AckDetail).HasColumnName("ack_detail").HasMaxLength(500);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc");
        builder.Property(x => x.AckedAtUtc).HasColumnName("acked_at_utc");

        builder.HasMany(x => x.Items)
            .WithOne()
            .HasForeignKey(i => i.BatchId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Items)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_disbursement_batches_tenant_id");
        builder.HasIndex(x => x.BatchNumber).IsUnique().HasDatabaseName("ux_disbursement_batches_number");
        builder.HasIndex(x => new { x.TenantId, x.Rail, x.FileDate, x.FileIdModifier })
            .IsUnique()
            .HasDatabaseName("ux_disbursement_batches_date_modifier");
    }
}

public sealed class DisbursementBatchItemConfiguration : IEntityTypeConfiguration<DisbursementBatchItem>
{
    public void Configure(EntityTypeBuilder<DisbursementBatchItem> builder)
    {
        builder.ToTable("disbursement_batch_items", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_disbursement_batch_items_seq_positive", "sequence_number > 0");
            t.HasCheckConstraint("ck_disbursement_batch_items_amount_positive", "amount_minor_units > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.BatchId).HasColumnName("batch_id").IsRequired();
        builder.Property(x => x.PaymentInstructionId).HasColumnName("payment_instruction_id");
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id").IsRequired();
        builder.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(64).IsRequired();
        builder.Property(x => x.TraceNumber).HasColumnName("trace_number").HasMaxLength(32).IsRequired();
        builder.Property(x => x.SequenceNumber).HasColumnName("sequence_number").IsRequired();

        builder.ComplexProperty(x => x.Amount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.ReturnCode).HasColumnName("return_code").HasMaxLength(32);
        builder.Property(x => x.Detail).HasColumnName("detail").HasMaxLength(500);

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_disbursement_batch_items_tenant_id");
        builder.HasIndex(x => x.BatchId).HasDatabaseName("ix_disbursement_batch_items_batch_id");
        builder.HasIndex(x => x.TraceNumber).HasDatabaseName("ix_disbursement_batch_items_trace");
    }
}
