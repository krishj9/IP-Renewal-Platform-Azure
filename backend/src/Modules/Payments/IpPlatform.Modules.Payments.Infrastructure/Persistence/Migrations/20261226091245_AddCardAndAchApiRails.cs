using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226091245_AddCardAndAchApiRails : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "inbound_webhook_events",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                provider = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                provider_event_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                event_type = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                payload_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                payload_json = table.Column<string>(type: "jsonb", nullable: false),
                received_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_inbound_webhook_events", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "tenant_payment_instruments",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                instrument_type = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                external_token = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                brand_or_bank = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                last4 = table.Column<string>(type: "char(4)", nullable: false),
                routing_last4 = table.Column<string>(type: "char(4)", nullable: true),
                exp_month = table.Column<int>(type: "integer", nullable: true),
                exp_year = table.Column<int>(type: "integer", nullable: true),
                verification_status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                failed_verify_attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                micro_deposit_a_minor = table.Column<long>(type: "bigint", nullable: true),
                micro_deposit_b_minor = table.Column<long>(type: "bigint", nullable: true),
                is_default = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                status_reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_tenant_payment_instruments", x => x.id);
                table.CheckConstraint("ck_instruments_failed_attempts_non_negative", "failed_verify_attempts >= 0");
                table.CheckConstraint("ck_instruments_no_pan_length", "char_length(last4) = 4");
            });

        migrationBuilder.CreateTable(
            name: "payment_instructions",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                invoice_id = table.Column<Guid>(type: "uuid", nullable: true),
                invoice_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: true),
                instrument_id = table.Column<Guid>(type: "uuid", nullable: false),
                rail = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                direction = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                sec_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                attempt_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                external_transaction_id = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                auth_expires_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                return_or_decline_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                last_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                dispute_fee_minor_units = table.Column<long>(type: "bigint", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                updated_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_instructions", x => x.id);
                table.CheckConstraint("ck_payment_instructions_amount_positive", "amount_minor_units > 0");
                table.CheckConstraint("ck_payment_instructions_attempt_non_negative", "attempt_count >= 0");
                table.ForeignKey(
                    name: "FK_payment_instructions_tenant_payment_instruments_instrument_~",
                    column: x => x.instrument_id,
                    principalSchema: "payments",
                    principalTable: "tenant_payment_instruments",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "payment_rail_attempts",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_instruction_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                phase = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                attempt_number = table.Column<int>(type: "integer", nullable: false),
                outcome = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                processor_fee_minor_units = table.Column<long>(type: "bigint", nullable: true),
                network_reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                failure_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                failure_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_payment_rail_attempts", x => x.id);
                table.CheckConstraint("ck_rail_attempts_attempt_positive", "attempt_number > 0");
                table.ForeignKey(
                    name: "FK_payment_rail_attempts_payment_instructions_payment_instruct~",
                    column: x => x.payment_instruction_id,
                    principalSchema: "payments",
                    principalTable: "payment_instructions",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ux_inbound_webhooks_provider_event",
            schema: "payments",
            table: "inbound_webhook_events",
            columns: new[] { "provider", "provider_event_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_payment_instructions_ext_tx",
            schema: "payments",
            table: "payment_instructions",
            column: "external_transaction_id");

        migrationBuilder.CreateIndex(
            name: "IX_payment_instructions_instrument_id",
            schema: "payments",
            table: "payment_instructions",
            column: "instrument_id");

        migrationBuilder.CreateIndex(
            name: "ix_payment_instructions_tenant_id",
            schema: "payments",
            table: "payment_instructions",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_rail_attempts_instruction_id",
            schema: "payments",
            table: "payment_rail_attempts",
            column: "payment_instruction_id");

        migrationBuilder.CreateIndex(
            name: "ix_rail_attempts_tenant_id",
            schema: "payments",
            table: "payment_rail_attempts",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_rail_attempts_tenant_idempotency",
            schema: "payments",
            table: "payment_rail_attempts",
            columns: new[] { "tenant_id", "idempotency_key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_payment_instruments_tenant_id",
            schema: "payments",
            table: "tenant_payment_instruments",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_payment_instruments_tenant_token",
            schema: "payments",
            table: "tenant_payment_instruments",
            columns: new[] { "tenant_id", "external_token" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "inbound_webhook_events",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "payment_rail_attempts",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "payment_instructions",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "tenant_payment_instruments",
            schema: "payments");
    }
}
