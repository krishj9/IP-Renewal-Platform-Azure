using IpPlatform.BuildingBlocks.Infrastructure.Persistence;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace IpPlatform.Modules.Docketing.Infrastructure.Persistence.Configurations;

public sealed class IpAssetConfiguration : IEntityTypeConfiguration<IpAsset>
{
    public void Configure(EntityTypeBuilder<IpAsset> builder)
    {
        builder.ToTable("ip_assets", DocketingDbContext.Schema, t =>
        {
            t.HasCheckConstraint(
                "ck_ip_assets_filing_lte_grant",
                "filing_date IS NULL OR filing_date <= grant_date");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.AssetType).HasColumnName("asset_type").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.Title).HasColumnName("title").HasMaxLength(250).IsRequired();
        builder.Property(x => x.OfficialNumber).HasColumnName("official_number").HasMaxLength(64).IsRequired();
        builder.Property(x => x.FilingDate).HasColumnName("filing_date");
        builder.Property(x => x.GrantDate).HasColumnName("grant_date").IsRequired();
        builder.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(x => x.UpdatedAtUtc).HasColumnName("updated_at_utc").IsRequired();

        builder.Property(x => x.Jurisdiction)
            .HasColumnName("jurisdiction_code")
            .HasColumnType("char(2)")
            .HasConversion(j => j.Value, v => JurisdictionCode.Create(v))
            .IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_ip_assets_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.Jurisdiction, x.OfficialNumber })
            .IsUnique()
            .HasDatabaseName("ux_ip_assets_tenant_jurisdiction_number");
    }
}

public sealed class DocketEventConfiguration : IEntityTypeConfiguration<DocketEvent>
{
    public void Configure(EntityTypeBuilder<DocketEvent> builder)
    {
        builder.ToTable("docket_events", DocketingDbContext.Schema, t =>
        {
            t.HasCheckConstraint(
                "ck_docket_events_window_order",
                "window_open_date <= due_date AND due_date <= grace_end_date AND raw_due_date <= due_date");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.AssetId).HasColumnName("asset_id").IsRequired();
        builder.Property(x => x.EventType).HasColumnName("event_type").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(x => x.WindowLabel).HasColumnName("window_label").HasMaxLength(40).IsRequired();
        builder.Property(x => x.VerificationStatus).HasColumnName("verification_status").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.VerifiedByActorId).HasColumnName("verified_by_actor_id").HasMaxLength(120);
        builder.Property(x => x.VerifiedAtUtc).HasColumnName("verified_at_utc");
        builder.Property(x => x.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();

        builder.ComplexProperty(x => x.Window, w =>
        {
            w.Property(p => p.WindowOpenDate).HasColumnName("window_open_date").IsRequired();
            w.Property(p => p.RawDueDate).HasColumnName("raw_due_date").IsRequired();
            w.Property(p => p.DueDate).HasColumnName("due_date").IsRequired();
            w.Property(p => p.GraceEndDate).HasColumnName("grace_end_date").IsRequired();
        });

        builder.ComplexProperty(x => x.RuleVersion, rv =>
        {
            rv.Property(p => p.Value).HasColumnName("rule_version").HasMaxLength(40).IsRequired();
        });

        builder.Ignore(x => x.DomainEvents);

        builder.HasOne<IpAsset>()
            .WithMany()
            .HasForeignKey(x => x.AssetId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_docket_events_tenant_id");
        builder.HasIndex(x => x.AssetId).HasDatabaseName("ix_docket_events_asset_id");
        builder.HasIndex(x => new { x.TenantId, x.AssetId, x.WindowLabel })
            .IsUnique()
            .HasDatabaseName("ux_docket_events_tenant_asset_window");
    }
}

public sealed class DocumentAttachmentConfiguration : IEntityTypeConfiguration<DocumentAttachment>
{
    public void Configure(EntityTypeBuilder<DocumentAttachment> builder)
    {
        builder.ToTable("document_attachments", DocketingDbContext.Schema, t =>
        {
            t.HasCheckConstraint("ck_document_attachments_size_positive", "file_size_bytes > 0");
            t.HasCheckConstraint("ck_document_attachments_pdf", "content_type = 'application/pdf'");
        });
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(x => x.TenantId).HasColumnName("tenant_id").IsRequired();
        builder.Property(x => x.OwnerType).HasColumnName("owner_type").HasConversion<string>().HasMaxLength(24).IsRequired();
        builder.Property(x => x.OwnerId).HasColumnName("owner_id").IsRequired();
        builder.Property(x => x.FileName).HasColumnName("file_name").HasMaxLength(255).IsRequired();
        builder.Property(x => x.ContentType).HasColumnName("content_type").HasMaxLength(100).IsRequired();
        builder.Property(x => x.FileSizeBytes).HasColumnName("file_size_bytes").IsRequired();
        builder.Property(x => x.BlobUri).HasColumnName("blob_uri").HasMaxLength(1000).IsRequired();
        builder.Property(x => x.Sha256Hash).HasColumnName("sha256_hash").HasColumnType("char(64)").IsRequired();
        builder.Property(x => x.UploadedByActorId).HasColumnName("uploaded_by_actor_id").HasMaxLength(120).IsRequired();
        builder.Property(x => x.UploadedAtUtc).HasColumnName("uploaded_at_utc").IsRequired();

        builder.Ignore(x => x.DomainEvents);

        builder.HasIndex(x => x.TenantId).HasDatabaseName("ix_document_attachments_tenant_id");
        builder.HasIndex(x => new { x.TenantId, x.OwnerType, x.OwnerId })
            .HasDatabaseName("ix_document_attachments_owner");
    }
}

public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", DocketingDbContext.Schema);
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
