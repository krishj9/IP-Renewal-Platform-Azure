using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Tenancy.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225172119_InitialTenancy : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "tenancy");

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            schema: "tenancy",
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
            name: "tenants",
            schema: "tenancy",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                legal_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                admin_full_name = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                billing_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                country_code = table.Column<string>(type: "char(2)", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tenants", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "subscriptions",
            schema: "tenancy",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                plan_tier = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                monthly_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                period_start = table.Column<DateOnly>(type: "date", nullable: false),
                period_end = table.Column<DateOnly>(type: "date", nullable: false),
                payment_method_brand = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                payment_method_last4 = table.Column<string>(type: "char(4)", nullable: false),
                payment_method_token = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                started_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_subscriptions", x => x.id);
                table.CheckConstraint("ck_subscriptions_monthly_amount_positive", "monthly_amount_minor_units > 0");
                table.CheckConstraint("ck_subscriptions_period_valid", "period_end > period_start");
                table.ForeignKey(
                    name: "FK_subscriptions_tenants_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "tenancy",
                    principalTable: "tenants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "software_invoices",
            schema: "tenancy",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                subscription_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                invoice_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                total_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                issued_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_software_invoices", x => x.id);
                table.CheckConstraint("ck_software_invoices_total_non_negative", "total_amount_minor_units >= 0");
                table.ForeignKey(
                    name: "FK_software_invoices_subscriptions_subscription_id",
                    column: x => x.subscription_id,
                    principalSchema: "tenancy",
                    principalTable: "subscriptions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_software_invoices_tenants_tenant_id",
                    column: x => x.tenant_id,
                    principalSchema: "tenancy",
                    principalTable: "tenants",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "invoice_line_items",
            schema: "tenancy",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                unit_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                line_total_minor_units = table.Column<long>(type: "bigint", nullable: false),
                line_total_currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_invoice_line_items", x => x.id);
                table.CheckConstraint("ck_invoice_line_items_quantity_positive", "quantity > 0");
                table.CheckConstraint("ck_invoice_line_items_total_non_negative", "line_total_minor_units >= 0");
                table.CheckConstraint("ck_invoice_line_items_unit_non_negative", "unit_amount_minor_units >= 0");
                table.ForeignKey(
                    name: "FK_invoice_line_items_software_invoices_invoice_id",
                    column: x => x.invoice_id,
                    principalSchema: "tenancy",
                    principalTable: "software_invoices",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_invoice_line_items_invoice_id",
            schema: "tenancy",
            table: "invoice_line_items",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_invoice_line_items_tenant_id",
            schema: "tenancy",
            table: "invoice_line_items",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_tenant_id",
            schema: "tenancy",
            table: "outbox_messages",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_outbox_messages_unprocessed",
            schema: "tenancy",
            table: "outbox_messages",
            column: "processed_at_utc",
            filter: "processed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_software_invoices_subscription_id",
            schema: "tenancy",
            table: "software_invoices",
            column: "subscription_id");

        migrationBuilder.CreateIndex(
            name: "ix_software_invoices_tenant_id",
            schema: "tenancy",
            table: "software_invoices",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_software_invoices_number",
            schema: "tenancy",
            table: "software_invoices",
            column: "invoice_number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_subscriptions_tenant_active",
            schema: "tenancy",
            table: "subscriptions",
            column: "tenant_id",
            unique: true,
            filter: "status = 'ACTIVE'");

        migrationBuilder.CreateIndex(
            name: "ix_tenants_legal_name",
            schema: "tenancy",
            table: "tenants",
            column: "legal_name");

        migrationBuilder.Sql(
            "CREATE UNIQUE INDEX ux_tenants_legal_name_lower ON tenancy.tenants (lower(legal_name));");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP INDEX IF EXISTS tenancy.ux_tenants_legal_name_lower;");

        migrationBuilder.DropTable(
            name: "invoice_line_items",
            schema: "tenancy");

        migrationBuilder.DropTable(
            name: "outbox_messages",
            schema: "tenancy");

        migrationBuilder.DropTable(
            name: "software_invoices",
            schema: "tenancy");

        migrationBuilder.DropTable(
            name: "subscriptions",
            schema: "tenancy");

        migrationBuilder.DropTable(
            name: "tenants",
            schema: "tenancy");
    }
}
