using IpPlatform.Modules.Payments.Domain.Aggregates;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Configurations;

public sealed class PositivePayIssueRecordConfiguration : IEntityTypeConfiguration<PositivePayIssueRecord>
{
    public void Configure(EntityTypeBuilder<PositivePayIssueRecord> builder)
    {
        builder.ToTable("positive_pay_issues", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_positive_pay_issues_amount_positive", "authorized_amount_minor_units > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.RenewalOrderId).HasColumnName("renewal_order_id");
        builder.Property(x => x.InstrumentKind).HasColumnName("instrument_kind").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.BankAccountMasked).HasColumnName("bank_account_masked").HasMaxLength(32).IsRequired();
        builder.Property(x => x.SerialOrCompanyId).HasColumnName("serial_or_company_id").HasMaxLength(32).IsRequired();
        builder.Property(x => x.PayeeOrOriginatorName).HasColumnName("payee_or_originator_name").HasMaxLength(160).IsRequired();

        builder.ComplexProperty(x => x.AuthorizedAmount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("authorized_amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.TransmittedBatchFile).HasColumnName("transmitted_batch_file").HasMaxLength(255);
        builder.Property(x => x.CreatedByActorId).HasColumnName("created_by_actor_id").HasMaxLength(120).IsRequired();
        builder.Property(x => x.IssuedAtUtc).HasColumnName("issued_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_positive_pay_issues_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.InstrumentKind, x.SerialOrCompanyId })
            .IsUnique()
            .HasDatabaseName("ux_positive_pay_issues_serial");
    }
}

public sealed class PositivePayExceptionConfiguration : IEntityTypeConfiguration<PositivePayException>
{
    public void Configure(EntityTypeBuilder<PositivePayException> builder)
    {
        builder.ToTable("positive_pay_exceptions", PaymentsDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_positive_pay_exceptions_amount_positive", "presented_amount_minor_units > 0");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.PositivePayIssueId).HasColumnName("positive_pay_issue_id");
        builder.Property(x => x.ExceptionTicketId).HasColumnName("exception_ticket_id");
        builder.Property(x => x.BankItemReference).HasColumnName("bank_item_reference").HasMaxLength(64).IsRequired();
        builder.Property(x => x.InstrumentKind).HasColumnName("instrument_kind").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.PresentedSerialOrCompanyId).HasColumnName("presented_serial_or_company_id").HasMaxLength(32).IsRequired();
        builder.Property(x => x.PresentedPayeeName).HasColumnName("presented_payee_name").HasMaxLength(160).IsRequired();

        builder.ComplexProperty(x => x.PresentedAmount, m =>
        {
            m.Property(p => p.AmountMinorUnits).HasColumnName("presented_amount_minor_units").IsRequired();
            m.Property(p => p.Currency).HasColumnName("currency").HasColumnType("char(3)").IsRequired();
        });

        builder.Property(x => x.IssuedPayeeName).HasColumnName("issued_payee_name").HasMaxLength(160);
        builder.Property(x => x.IssuedAmountMinorUnits).HasColumnName("issued_amount_minor_units");
        builder.Property(x => x.IssueCreatedByActorId).HasColumnName("issue_created_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.MismatchReason).HasColumnName("mismatch_reason").HasMaxLength(64).IsRequired();
        builder.Property(x => x.CutoffAtUtc).HasColumnName("cutoff_at_utc").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(x => x.Decision).HasColumnName("decision").HasConversion<string>().HasMaxLength(16);
        builder.Property(x => x.DecidedByActorId).HasColumnName("decided_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.DecisionNotes).HasColumnName("decision_notes").HasMaxLength(500);
        builder.Property(x => x.DecidedAtUtc).HasColumnName("decided_at_utc");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_positive_pay_exceptions_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.BankItemReference })
            .IsUnique()
            .HasDatabaseName("ux_positive_pay_exceptions_bank_ref");
    }
}
