using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226093131_AddPositivePayControls : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "positive_pay_exceptions",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                positive_pay_issue_id = table.Column<Guid>(type: "uuid", nullable: true),
                exception_ticket_id = table.Column<Guid>(type: "uuid", nullable: true),
                bank_item_reference = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                instrument_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                presented_serial_or_company_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                presented_payee_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                issued_payee_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: true),
                issued_amount_minor_units = table.Column<long>(type: "bigint", nullable: true),
                issue_created_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                mismatch_reason = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                cutoff_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                decision = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                decided_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                decision_notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                decided_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                presented_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_positive_pay_exceptions", x => x.id);
                table.CheckConstraint("ck_positive_pay_exceptions_amount_positive", "presented_amount_minor_units > 0");
            });

        migrationBuilder.CreateTable(
            name: "positive_pay_issues",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                instrument_kind = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                bank_account_masked = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                serial_or_company_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                payee_or_originator_name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                transmitted_batch_file = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                created_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                issued_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                authorized_amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_positive_pay_issues", x => x.id);
                table.CheckConstraint("ck_positive_pay_issues_amount_positive", "authorized_amount_minor_units > 0");
            });

        migrationBuilder.CreateIndex(
            name: "ix_positive_pay_exceptions_tenant_id",
            schema: "payments",
            table: "positive_pay_exceptions",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_positive_pay_exceptions_bank_ref",
            schema: "payments",
            table: "positive_pay_exceptions",
            columns: new[] { "tenant_id", "bank_item_reference" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_positive_pay_issues_tenant_id",
            schema: "payments",
            table: "positive_pay_issues",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_positive_pay_issues_serial",
            schema: "payments",
            table: "positive_pay_issues",
            columns: new[] { "tenant_id", "instrument_kind", "serial_or_company_id" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "positive_pay_exceptions",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "positive_pay_issues",
            schema: "payments");
    }
}
