using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;

public sealed class RenewalOrderConfiguration : IEntityTypeConfiguration<RenewalOrder>
{
    public void Configure(EntityTypeBuilder<RenewalOrder> builder)
    {
        builder.ToTable("renewal_orders", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint(
                "ck_renewal_orders_fees_non_negative",
                "quoted_pto_minor_units >= 0 AND quoted_agent_minor_units >= 0 AND quoted_service_minor_units >= 0");
            t.HasCheckConstraint("ck_renewal_orders_attempt_non_negative", "attempt_count >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.DocketEventId).HasColumnName("docket_event_id").IsRequired();
        builder.Property(x => x.AssetId).HasColumnName("asset_id").IsRequired();
        builder.Property(x => x.AssetType).HasColumnName("asset_type").HasMaxLength(24).IsRequired();
        builder.Property(x => x.JurisdictionCode).HasColumnName("jurisdiction_code").HasColumnType("char(2)").IsRequired();
        builder.Property(x => x.WindowLabel).HasColumnName("window_label").HasMaxLength(40).IsRequired();
        builder.Property(x => x.DueDate).HasColumnName("due_date").IsRequired();
        builder.Property(x => x.GraceEndDate).HasColumnName("grace_end_date").IsRequired();
        builder.Property(x => x.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(24).IsRequired();

        builder.ComplexProperty(x => x.QuotedPtoFee, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("quoted_pto_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.ComplexProperty(x => x.QuotedAgentFee, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("quoted_agent_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("quoted_agent_currency").HasColumnType("char(3)").IsRequired();
        });

        builder.ComplexProperty(x => x.QuotedServiceFee, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("quoted_service_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("quoted_service_currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.ActualPtoFeeMinorUnits).HasColumnName("actual_pto_minor_units");
        builder.Property(x => x.ActualAgentFeeMinorUnits).HasColumnName("actual_agent_minor_units");
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CashReconciliationStatus)
            .HasColumnName("cash_reconciliation_status")
            .HasConversion<string>()
            .HasMaxLength(40)
            .HasDefaultValue(Domain.Enums.CashReconciliationStatus.UNRECONCILED)
            .IsRequired();
        builder.Property(x => x.AttemptCount).HasColumnName("attempt_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.InstructedByActorId).HasColumnName("instructed_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.InstructedAtUtc).HasColumnName("instructed_at_utc");
        builder.Property(x => x.ApprovedByActorId).HasColumnName("approved_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.ApprovedAtUtc).HasColumnName("approved_at_utc");
        builder.Property(x => x.ConfirmedReceiptDocumentId).HasColumnName("confirmed_receipt_document_id");
        builder.Property(x => x.ExternalReceiptReference).HasColumnName("external_receipt_reference").HasMaxLength(120);
        builder.Property(x => x.ConfirmedAtUtc).HasColumnName("confirmed_at_utc");
        builder.Property(x => x.LastExceptionReason).HasColumnName("last_exception_reason").HasMaxLength(500);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);
        builder.Ignore(x => x.QuotedFees);
        builder.Ignore(x => x.ActualPtoFeeOrQuoted);
        builder.Ignore(x => x.ActualAgentFeeOrQuoted);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_renewal_orders_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.DocketEventId })
            .IsUnique()
            .HasDatabaseName("ux_renewal_orders_tenant_docket_event");
    }
}

public sealed class PtoTransactionConfiguration : IEntityTypeConfiguration<PtoTransaction>
{
    public void Configure(EntityTypeBuilder<PtoTransaction> builder)
    {
        builder.ToTable("pto_transactions", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_pto_transactions_attempt_positive", "attempt_number > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id").IsRequired();
        builder.Property(x => x.Channel).HasColumnName("channel").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(64)
            .HasConversion(k => k.Value, v => IdempotencyKey.FromExisting(v))
            .IsRequired();
        builder.Property(x => x.AttemptNumber).HasColumnName("attempt_number").IsRequired();
        builder.Property(x => x.BatchId).HasColumnName("batch_id").HasMaxLength(64);
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.ExternalReference).HasColumnName("external_reference").HasMaxLength(120);
        builder.Property(x => x.ReceiptDocumentId).HasColumnName("receipt_document_id");
        builder.Property(x => x.ActualPtoFeeMinorUnits).HasColumnName("actual_pto_minor_units");
        builder.Property(x => x.ActualAgentFeeMinorUnits).HasColumnName("actual_agent_minor_units");
        builder.Property(x => x.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        builder.Property(x => x.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        builder.Property(x => x.FailureDetail).HasColumnName("failure_detail").HasMaxLength(500);
        builder.Property(x => x.SubmittedAtUtc).HasColumnName("submitted_at_utc").IsRequired();
        builder.Property(x => x.ReconciledAtUtc).HasColumnName("reconciled_at_utc");

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<RenewalOrder>()
            .WithMany()
            .HasForeignKey(x => x.RenewalOrderId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_pto_transactions_tenant_id");
        builder.HasIndex(x => x.RenewalOrderId).HasDatabaseName("ix_pto_transactions_order_id");
        builder.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_pto_transactions_idempotency_key");
    }
}

public sealed class RenewalInvoiceConfiguration : IEntityTypeConfiguration<RenewalInvoice>
{
    public void Configure(EntityTypeBuilder<RenewalInvoice> builder)
    {
        builder.ToTable("renewal_invoices", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_renewal_invoices_total_non_negative", "total_amount_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id").IsRequired();
        builder.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.InvoiceType).HasColumnName("invoice_type").HasMaxLength(24).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.IssuedAtUtc).HasColumnName("issued_at_utc").IsRequired();
        builder.Property(x => x.DueAtUtc).HasColumnName("due_at_utc").IsRequired();

        builder.ComplexProperty(x => x.TotalAmount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("total_amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.HasMany(x => x.LineItems)
            .WithOne()
            .HasForeignKey(li => li.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.LineItems)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<RenewalOrder>()
            .WithMany()
            .HasForeignKey(x => x.RenewalOrderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_renewal_invoices_tenant_id");
        builder.HasIndex(x => x.InvoiceNumber).IsUnique().HasDatabaseName("ux_renewal_invoices_number");
        builder.HasIndex(x => new { x.TenantId, x.RenewalOrderId })
            .IsUnique()
            .HasDatabaseName("ux_renewal_invoices_order");
    }
}

public sealed class RenewalInvoiceLineItemConfiguration : IEntityTypeConfiguration<RenewalInvoiceLineItem>
{
    public void Configure(EntityTypeBuilder<RenewalInvoiceLineItem> builder)
    {
        builder.ToTable("renewal_invoice_line_items", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_renewal_invoice_line_items_quantity_positive", "quantity > 0");
            t.HasCheckConstraint("ck_renewal_invoice_line_items_non_negative", "unit_amount_minor_units >= 0 AND line_total_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvoiceId).HasColumnName("invoice_id").IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Quantity).HasColumnName("quantity").IsRequired();

        builder.ComplexProperty(x => x.UnitAmount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("unit_amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.ComplexProperty(x => x.LineTotal, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("line_total_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("line_total_currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_renewal_invoice_line_items_tenant_id");
        builder.HasIndex(x => x.InvoiceId).HasDatabaseName("ix_renewal_invoice_line_items_invoice_id");
    }
}

public sealed class PaymentsOutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", PaymentsDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        builder.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();
        builder.Property(x => x.ProcessedAtUtc).HasColumnName("processed_at_utc");
        builder.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.Error).HasColumnName("error");

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_payments_outbox_tenant_id");
        builder.HasIndex(x => x.ProcessedAtUtc)
            .HasFilter("processed_at_utc IS NULL")
            .HasDatabaseName("ix_payments_outbox_unprocessed");
    }
}
