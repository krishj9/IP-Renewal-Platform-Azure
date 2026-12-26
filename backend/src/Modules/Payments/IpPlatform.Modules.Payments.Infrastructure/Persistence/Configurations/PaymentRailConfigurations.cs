using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;

public sealed class TenantPaymentInstrumentConfiguration : IEntityTypeConfiguration<TenantPaymentInstrument>
{
    public void Configure(EntityTypeBuilder<TenantPaymentInstrument> builder)
    {
        builder.ToTable("tenant_payment_instruments", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_instruments_no_pan_length", "char_length(last4) = 4");
            t.HasCheckConstraint("ck_instruments_failed_attempts_non_negative", "failed_verify_attempts >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InstrumentType).HasColumnName("instrument_type").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.ExternalToken).HasColumnName("external_token").HasMaxLength(128).IsRequired();
        builder.Property(x => x.BrandOrBank).HasColumnName("brand_or_bank").HasMaxLength(80).IsRequired();
        builder.Property(x => x.Last4).HasColumnName("last4").HasColumnType("char(4)").IsRequired();
        builder.Property(x => x.RoutingLast4).HasColumnName("routing_last4").HasColumnType("char(4)");
        builder.Property(x => x.ExpMonth).HasColumnName("exp_month");
        builder.Property(x => x.ExpYear).HasColumnName("exp_year");
        builder.Property(x => x.VerificationStatus).HasColumnName("verification_status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.FailedVerifyAttempts).HasColumnName("failed_verify_attempts").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.MicroDepositAMinorUnits).HasColumnName("micro_deposit_a_minor");
        builder.Property(x => x.MicroDepositBMinorUnits).HasColumnName("micro_deposit_b_minor");
        builder.Property(x => x.IsDefault).HasColumnName("is_default").HasDefaultValue(false).IsRequired();
        builder.Property(x => x.StatusReason).HasColumnName("status_reason").HasMaxLength(300);
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_payment_instruments_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.ExternalToken })
            .IsUnique()
            .HasDatabaseName("ux_payment_instruments_tenant_token");
    }
}

public sealed class PaymentInstructionConfiguration : IEntityTypeConfiguration<PaymentInstruction>
{
    public void Configure(EntityTypeBuilder<PaymentInstruction> builder)
    {
        builder.ToTable("payment_instructions", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_payment_instructions_amount_positive", "amount_minor_units > 0");
            t.HasCheckConstraint("ck_payment_instructions_attempt_non_negative", "attempt_count >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id");
        builder.Property(x => x.InvoiceId).HasColumnName("invoice_id");
        builder.Property(x => x.InvoiceKind).HasColumnName("invoice_kind").HasMaxLength(24);
        builder.Property(x => x.InstrumentId).HasColumnName("instrument_id").IsRequired();
        builder.Property(x => x.Rail).HasColumnName("rail").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Direction).HasColumnName("direction").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.SecCode).HasColumnName("sec_code").HasMaxLength(8);

        builder.ComplexProperty(x => x.Amount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.AttemptCount).HasColumnName("attempt_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.ExternalTransactionId).HasColumnName("external_transaction_id").HasMaxLength(128);
        builder.Property(x => x.AuthExpiresAtUtc).HasColumnName("auth_expires_at_utc");
        builder.Property(x => x.ReturnOrDeclineCode).HasColumnName("return_or_decline_code").HasMaxLength(64);
        builder.Property(x => x.LastDetail).HasColumnName("last_detail").HasMaxLength(500);
        builder.Property(x => x.DisputeFeeMinorUnits).HasColumnName("dispute_fee_minor_units");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.HasMany(x => x.Attempts)
            .WithOne()
            .HasForeignKey(a => a.PaymentInstructionId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.Attempts)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<TenantPaymentInstrument>()
            .WithMany()
            .HasForeignKey(x => x.InstrumentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_payment_instructions_tenant_id");
        builder.HasIndex(x => x.ExternalTransactionId).HasDatabaseName("ix_payment_instructions_ext_tx");
    }
}

public sealed class PaymentRailAttemptConfiguration : IEntityTypeConfiguration<PaymentRailAttempt>
{
    public void Configure(EntityTypeBuilder<PaymentRailAttempt> builder)
    {
        builder.ToTable("payment_rail_attempts", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_rail_attempts_attempt_positive", "attempt_number > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.PaymentInstructionId).HasColumnName("payment_instruction_id").IsRequired();
        builder.Property(x => x.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(64)
            .HasConversion(k => k.Value, v => IdempotencyKey.FromExisting(v))
            .IsRequired();
        builder.Property(x => x.Phase).HasColumnName("phase").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.AttemptNumber).HasColumnName("attempt_number").IsRequired();
        builder.Property(x => x.Outcome).HasColumnName("outcome").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.ProcessorFeeMinorUnits).HasColumnName("processor_fee_minor_units");
        builder.Property(x => x.NetworkReference).HasColumnName("network_reference").HasMaxLength(120);
        builder.Property(x => x.FailureCode).HasColumnName("failure_code").HasMaxLength(64);
        builder.Property(x => x.FailureDetail).HasColumnName("failure_detail").HasMaxLength(500);
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_rail_attempts_tenant_id");
        builder.HasIndex(x => x.PaymentInstructionId).HasDatabaseName("ix_rail_attempts_instruction_id");
        builder.HasIndex(x => new { x.TenantId, x.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("ux_rail_attempts_tenant_idempotency");
    }
}

public sealed class InboundWebhookEventConfiguration : IEntityTypeConfiguration<InboundWebhookEvent>
{
    public void Configure(EntityTypeBuilder<InboundWebhookEvent> builder)
    {
        builder.ToTable("inbound_webhook_events", PaymentsDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.Provider).HasColumnName("provider").HasMaxLength(40).IsRequired();
        builder.Property(x => x.ProviderEventId).HasColumnName("provider_event_id").HasMaxLength(128).IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(80).IsRequired();
        builder.Property(x => x.PayloadSha256).HasColumnName("payload_sha256").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.ReceivedAtUtc).HasColumnName("received_at_utc").IsRequired();

        builder.HasIndex(x => new { x.Provider, x.ProviderEventId })
            .IsUnique()
            .HasDatabaseName("ux_inbound_webhooks_provider_event");
    }
}
