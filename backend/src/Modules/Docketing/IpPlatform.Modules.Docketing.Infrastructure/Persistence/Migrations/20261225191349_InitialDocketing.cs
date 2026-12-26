using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Docketing.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225191349_InitialDocketing : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "docketing");

        migrationBuilder.CreateTable(
            name: "document_attachments",
            schema: "docketing",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                owner_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                content_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                file_size_bytes = table.Column<long>(type: "bigint", nullable: false),
                blob_uri = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                sha256_hash = table.Column<string>(type: "char(64)", nullable: false),
                uploaded_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                uploaded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_document_attachments", x => x.id);
                table.CheckConstraint("ck_document_attachments_pdf", "content_type = 'application/pdf'");
                table.CheckConstraint("ck_document_attachments_size_positive", "file_size_bytes > 0");
            });

        migrationBuilder.CreateTable(
            name: "ip_assets",
            schema: "docketing",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                asset_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                jurisdiction_code = table.Column<string>(type: "char(2)", nullable: false),
                title = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                official_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                filing_date = table.Column<DateOnly>(type: "date", nullable: true),
                grant_date = table.Column<DateOnly>(type: "date", nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ip_assets", x => x.id);
                table.CheckConstraint("ck_ip_assets_filing_lte_grant", "filing_date IS NULL OR filing_date <= grant_date");
            });

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            schema: "docketing",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_type = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false),
                occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                processed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                retry_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                error = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_outbox_messages", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "docket_events",
            schema: "docketing",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                event_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                window_label = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                verification_status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                verified_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                verified_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                rule_version = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                grace_end_date = table.Column<DateOnly>(type: "date", nullable: false),
                raw_due_date = table.Column<DateOnly>(type: "date", nullable: false),
                window_open_date = table.Column<DateOnly>(type: "date", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_docket_events", x => x.id);
                table.CheckConstraint("ck_docket_events_window_order", "window_open_date <= due_date AND due_date <= grace_end_date AND raw_due_date <= due_date");
                table.ForeignKey(
                    name: "FK_docket_events_ip_assets_asset_id",
                    column: x => x.asset_id,
                    principalSchema: "docketing",
                    principalTable: "ip_assets",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_docket_events_asset_id",
            schema: "docketing",
            table: "docket_events",
            column: "asset_id");

        migrationBuilder.CreateIndex(
            name: "ix_docket_events_tenant_id",
            schema: "docketing",
            table: "docket_events",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_docket_events_tenant_asset_window",
            schema: "docketing",
            table: "docket_events",
            columns: new[] { "tenant_id", "asset_id", "window_label" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_document_attachments_owner",
            schema: "docketing",
            table: "document_attachments",
            columns: new[] { "tenant_id", "owner_type", "owner_id" });

        migrationBuilder.CreateIndex(
            name: "ix_document_attachments_tenant_id",
            schema: "docketing",
            table: "document_attachments",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_ip_assets_tenant_id",
            schema: "docketing",
            table: "ip_assets",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_ip_assets_tenant_jurisdiction_number",
            schema: "docketing",
            table: "ip_assets",
            columns: new[] { "tenant_id", "jurisdiction_code", "official_number" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_tenant_id",
            schema: "docketing",
            table: "outbox_messages",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_unprocessed",
            schema: "docketing",
            table: "outbox_messages",
            column: "processed_at_utc",
            filter: "processed_at_utc IS NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "docket_events",
            schema: "docketing");

        migrationBuilder.DropTable(
            name: "document_attachments",
            schema: "docketing");

        migrationBuilder.DropTable(
            name: "outbox_messages",
            schema: "docketing");

        migrationBuilder.DropTable(
            name: "ip_assets",
            schema: "docketing");
    }
}
