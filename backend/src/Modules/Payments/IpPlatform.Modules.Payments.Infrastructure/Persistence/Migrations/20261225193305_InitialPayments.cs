using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225193305_InitialPayments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "payments");

        migrationBuilder.CreateTable(
            name: "outbox_messages",
            schema: "payments",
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
            name: "renewal_orders",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                docket_event_id = table.Column<Guid>(type: "uuid", nullable: false),
                asset_id = table.Column<Guid>(type: "uuid", nullable: false),
                asset_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                jurisdiction_code = table.Column<string>(type: "char(2)", nullable: false),
                window_label = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                grace_end_date = table.Column<DateOnly>(type: "date", nullable: false),
                channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                actual_pto_minor_units = table.Column<long>(type: "bigint", nullable: true),
                actual_agent_minor_units = table.Column<long>(type: "bigint", nullable: true),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                attempt_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                instructed_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                instructed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                approved_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                approved_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                confirmed_receipt_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                external_receipt_reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                confirmed_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                last_exception_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                quoted_agent_minor_units = table.Column<long>(type: "bigint", nullable: false),
                quoted_agent_currency = table.Column<string>(type: "char(3)", nullable: false),
                quoted_pto_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                quoted_service_minor_units = table.Column<long>(type: "bigint", nullable: false),
                quoted_service_currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_renewal_orders", x => x.id);
                table.CheckConstraint("ck_renewal_orders_attempt_non_negative", "attempt_count >= 0");
                table.CheckConstraint("ck_renewal_orders_fees_non_negative", "quoted_pto_minor_units >= 0 AND quoted_agent_minor_units >= 0 AND quoted_service_minor_units >= 0");
            });

        migrationBuilder.CreateTable(
            name: "pto_transactions",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                attempt_number = table.Column<int>(type: "integer", nullable: false),
                batch_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                external_reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                receipt_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                actual_pto_minor_units = table.Column<long>(type: "bigint", nullable: true),
                actual_agent_minor_units = table.Column<long>(type: "bigint", nullable: true),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                failure_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                submitted_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                reconciled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_pto_transactions", x => x.id);
                table.CheckConstraint("ck_pto_transactions_attempt_positive", "attempt_number > 0");
                table.ForeignKey(
                    name: "FK_pto_transactions_renewal_orders_renewal_order_id",
                    column: x => x.renewal_order_id,
                    principalSchema: "payments",
                    principalTable: "renewal_orders",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "renewal_invoices",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_number = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                invoice_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                issued_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                due_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                total_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_renewal_invoices", x => x.id);
                table.CheckConstraint("ck_renewal_invoices_total_non_negative", "total_amount_minor_units >= 0");
                table.ForeignKey(
                    name: "FK_renewal_invoices_renewal_orders_renewal_order_id",
                    column: x => x.renewal_order_id,
                    principalSchema: "payments",
                    principalTable: "renewal_orders",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "renewal_invoice_line_items",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                description = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                quantity = table.Column<int>(type: "integer", nullable: false),
                line_total_minor_units = table.Column<long>(type: "bigint", nullable: false),
                line_total_currency = table.Column<string>(type: "char(3)", nullable: false),
                unit_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_renewal_invoice_line_items", x => x.id);
                table.CheckConstraint("ck_renewal_invoice_line_items_non_negative", "unit_amount_minor_units >= 0 AND line_total_minor_units >= 0");
                table.CheckConstraint("ck_renewal_invoice_line_items_quantity_positive", "quantity > 0");
                table.ForeignKey(
                    name: "FK_renewal_invoice_line_items_renewal_invoices_invoice_id",
                    column: x => x.invoice_id,
                    principalSchema: "payments",
                    principalTable: "renewal_invoices",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_payments_outbox_tenant_id",
            schema: "payments",
            table: "outbox_messages",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_payments_outbox_unprocessed",
            schema: "payments",
            table: "outbox_messages",
            column: "processed_at_utc",
            filter: "processed_at_utc IS NULL");

        migrationBuilder.CreateIndex(
            name: "ix_pto_transactions_order_id",
            schema: "payments",
            table: "pto_transactions",
            column: "renewal_order_id");

        migrationBuilder.CreateIndex(
            name: "ix_pto_transactions_tenant_id",
            schema: "payments",
            table: "pto_transactions",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_pto_transactions_idempotency_key",
            schema: "payments",
            table: "pto_transactions",
            columns: new[] { "tenant_id", "idempotency_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_renewal_invoice_line_items_invoice_id",
            schema: "payments",
            table: "renewal_invoice_line_items",
            column: "invoice_id");

        migrationBuilder.CreateIndex(
            name: "ix_renewal_invoice_line_items_tenant_id",
            schema: "payments",
            table: "renewal_invoice_line_items",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "IX_renewal_invoices_renewal_order_id",
            schema: "payments",
            table: "renewal_invoices",
            column: "renewal_order_id");

        migrationBuilder.CreateIndex(
            name: "ix_renewal_invoices_tenant_id",
            schema: "payments",
            table: "renewal_invoices",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_renewal_invoices_number",
            schema: "payments",
            table: "renewal_invoices",
            column: "invoice_number",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_renewal_invoices_order",
            schema: "payments",
            table: "renewal_invoices",
            columns: new[] { "tenant_id", "renewal_order_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_renewal_orders_tenant_id",
            schema: "payments",
            table: "renewal_orders",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_renewal_orders_tenant_docket_event",
            schema: "payments",
            table: "renewal_orders",
            columns: new[] { "tenant_id", "docket_event_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "outbox_messages",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "pto_transactions",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "renewal_invoice_line_items",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "renewal_invoices",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "renewal_orders",
            schema: "payments");
    }
}
