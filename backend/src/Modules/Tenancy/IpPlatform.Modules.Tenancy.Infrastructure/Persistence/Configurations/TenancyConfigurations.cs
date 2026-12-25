using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Tenancy.Domain.Aggregates;
using IpPlatform.Modules.Tenancy.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence.Configurations;

public sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        builder.ToTable("tenants", TenancyDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.LegalName).HasColumnName("legal_name").HasMaxLength(200).IsRequired();
        builder.Property(x => x.AdminFullName).HasColumnName("admin_full_name").HasMaxLength(150).IsRequired();
        builder.Property(x => x.BillingEmail).HasColumnName("billing_email").HasMaxLength(254).IsRequired();
        builder.Property(x => x.CountryCode).HasColumnName("country_code").HasColumnType("char(2)").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.LegalName)
            .HasDatabaseName("ix_tenants_legal_name");
    }
}

public sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> builder)
    {
        builder.ToTable("subscriptions", TenancyDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_subscriptions_monthly_amount_positive", "monthly_amount_minor_units > 0");
            t.HasCheckConstraint("ck_subscriptions_period_valid", "period_end > period_start");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.PlanTier).HasColumnName("plan_tier").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.StartedAtUtc).HasColumnName("started_at_utc").IsRequired();

        builder.ComplexProperty(x => x.MonthlyFee, money =>
        {
            money.Property(m => m.AmountMinorUnits).HasColumnName("monthly_amount_minor_units").IsRequired();
            money.Property(m => m.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.ComplexProperty(x => x.BillingCycle, cycle =>
        {
            cycle.Property(c => c.PeriodStart).HasColumnName("period_start").IsRequired();
            cycle.Property(c => c.PeriodEnd).HasColumnName("period_end").IsRequired();
        });

        builder.ComplexProperty(x => x.PaymentMethod, pm =>
        {
            pm.Property(p => p.Brand).HasColumnName("payment_method_brand").HasMaxLength(32).IsRequired();
            pm.Property(p => p.Last4).HasColumnName("payment_method_last4").HasColumnType("char(4)").IsRequired();
            pm.Property(p => p.ExternalToken).HasColumnName("payment_method_token").HasMaxLength(128).IsRequired();
        });

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_subscriptions_tenant_id");
        builder.HasIndex(x => x.TenantId)
            .IsUnique()
            .HasFilter("status = 'ACTIVE'")
            .HasDatabaseName("ux_subscriptions_tenant_active");
    }
}

public sealed class SoftwareInvoiceConfiguration : IEntityTypeConfiguration<SoftwareInvoice>
{
    public void Configure(EntityTypeBuilder<SoftwareInvoice> builder)
    {
        builder.ToTable("software_invoices", TenancyDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_software_invoices_total_non_negative", "total_amount_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.SubscriptionId).HasColumnName("subscription_id").IsRequired();
        builder.Property(x => x.InvoiceNumber).HasColumnName("invoice_number").HasMaxLength(40).IsRequired();
        builder.Property(x => x.InvoiceType).HasColumnName("invoice_type").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.IssuedAtUtc).HasColumnName("issued_at_utc").IsRequired();
        builder.Property(x => x.DueAtUtc).HasColumnName("due_at_utc").IsRequired();

        builder.ComplexProperty(x => x.TotalAmount, money =>
        {
            money.Property(m => m.AmountMinorUnits).HasColumnName("total_amount_minor_units").IsRequired();
            money.Property(m => m.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.HasMany(x => x.LineItems)
            .WithOne()
            .HasForeignKey(li => li.InvoiceId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.Navigation(x => x.LineItems)
            .UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<Tenant>()
            .WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Subscription>()
            .WithMany()
            .HasForeignKey(x => x.SubscriptionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_software_invoices_tenant_id");
        builder.HasIndex(x => x.InvoiceNumber).IsUnique().HasDatabaseName("ux_software_invoices_number");
    }
}

public sealed class InvoiceLineItemConfiguration : IEntityTypeConfiguration<InvoiceLineItem>
{
    public void Configure(EntityTypeBuilder<InvoiceLineItem> builder)
    {
        builder.ToTable("invoice_line_items", TenancyDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_invoice_line_items_quantity_positive", "quantity > 0");
            t.HasCheckConstraint("ck_invoice_line_items_unit_non_negative", "unit_amount_minor_units >= 0");
            t.HasCheckConstraint("ck_invoice_line_items_total_non_negative", "line_total_minor_units >= 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.InvoiceId).HasColumnName("invoice_id").IsRequired();
        builder.Property(x => x.Category).HasColumnName("category").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.Description).HasColumnName("description").HasMaxLength(300).IsRequired();
        builder.Property(x => x.Quantity).HasColumnName("quantity").IsRequired();

        builder.ComplexProperty(x => x.UnitAmount, money =>
        {
            money.Property(m => m.AmountMinorUnits).HasColumnName("unit_amount_minor_units").IsRequired();
            money.Property(m => m.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.ComplexProperty(x => x.LineTotal, money =>
        {
            money.Property(m => m.AmountMinorUnits).HasColumnName("line_total_minor_units").IsRequired();
            money.Property(m => m.Currency).HasColumnName("line_total_currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_invoice_line_items_tenant_id");
        builder.HasIndex(x => x.InvoiceId).HasDatabaseName("ix_invoice_line_items_invoice_id");
    }
}

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", TenancyDbContext.Schema);
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasMaxLength(200).IsRequired();
        builder.Property(x => x.PayloadJson).HasColumnName("payload_json").HasColumnType("jsonb").IsRequired();
        builder.Property(x => x.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();
        builder.Property(x => x.ProcessedAtUtc).HasColumnName("processed_at_utc");
        builder.Property(x => x.RetryCount).HasColumnName("retry_count").HasDefaultValue(0).IsRequired();
        builder.Property(x => x.Error).HasColumnName("error");

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_outbox_messages_tenant_id");
        builder.HasIndex(x => x.ProcessedAtUtc)
            .HasFilter("processed_at_utc IS NULL")
            .HasDatabaseName("ix_outbox_messages_unprocessed");
    }
}
