using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226093629_AddBai2AndThreeWayReconciliation : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "cash_reconciliation_status",
            schema: "payments",
            table: "renewal_orders",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            defaultValue: "UNRECONCILED");

        migrationBuilder.CreateTable(
            name: "bai2_statement_files",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                sender_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                receiver_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                file_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                as_of_date = table.Column<DateOnly>(type: "date", nullable: false),
                file_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                opening_ledger_minor_units = table.Column<long>(type: "bigint", nullable: false),
                closing_ledger_minor_units = table.Column<long>(type: "bigint", nullable: false),
                total_credits_minor_units = table.Column<long>(type: "bigint", nullable: false),
                total_debits_minor_units = table.Column<long>(type: "bigint", nullable: false),
                file_control_total_minor_units = table.Column<long>(type: "bigint", nullable: false),
                record_count = table.Column<int>(type: "integer", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                ingested_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bai2_statement_files", x => x.id);
                table.CheckConstraint("ck_bai2_files_record_count_positive", "record_count > 0");
            });

        migrationBuilder.CreateTable(
            name: "cash_reconciliation_matches",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: true),
                payment_instruction_id = table.Column<Guid>(type: "uuid", nullable: true),
                bai2_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                receipt_document_id = table.Column<Guid>(type: "uuid", nullable: true),
                match_mode = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                obligation_minor_units = table.Column<long>(type: "bigint", nullable: false),
                bank_settled_minor_units = table.Column<long>(type: "bigint", nullable: false),
                variance_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                reconciled_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_cash_reconciliation_matches", x => x.id);
            });

        migrationBuilder.CreateTable(
            name: "suspense_ledger_entries",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                bai2_line_id = table.Column<Guid>(type: "uuid", nullable: false),
                exception_ticket_id = table.Column<Guid>(type: "uuid", nullable: true),
                suspense_type = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                resolution_notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                resolved_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                resolved_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_suspense_ledger_entries", x => x.id);
                table.CheckConstraint("ck_suspense_amount_non_negative", "amount_minor_units >= 0");
            });

        migrationBuilder.CreateTable(
            name: "bai2_transaction_lines",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                statement_file_id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                account_number_masked = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                type_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                direction = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                bank_reference = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                customer_reference = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                remittance_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                match_status = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_bai2_transaction_lines", x => x.id);
                table.CheckConstraint("ck_bai2_lines_amount_non_negative", "amount_minor_units >= 0");
                table.ForeignKey(
                    name: "FK_bai2_transaction_lines_bai2_statement_files_statement_file_~",
                    column: x => x.statement_file_id,
                    principalSchema: "payments",
                    principalTable: "bai2_statement_files",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "variance_journal_lines",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                cash_reconciliation_match_id = table.Column<Guid>(type: "uuid", nullable: false),
                category = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                variance_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                explanation = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                recorded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_variance_journal_lines", x => x.id);
                table.ForeignKey(
                    name: "FK_variance_journal_lines_cash_reconciliation_matches_cash_rec~",
                    column: x => x.cash_reconciliation_match_id,
                    principalSchema: "payments",
                    principalTable: "cash_reconciliation_matches",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_bai2_files_tenant_id",
            schema: "payments",
            table: "bai2_statement_files",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_bai2_files_sender_file_id",
            schema: "payments",
            table: "bai2_statement_files",
            columns: new[] { "tenant_id", "sender_id", "file_id" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_bai2_files_sha256",
            schema: "payments",
            table: "bai2_statement_files",
            columns: new[] { "tenant_id", "file_sha256" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_bai2_lines_tenant_id",
            schema: "payments",
            table: "bai2_transaction_lines",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_bai2_lines_file_bank_ref",
            schema: "payments",
            table: "bai2_transaction_lines",
            columns: new[] { "statement_file_id", "bank_reference" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ix_cash_recon_matches_bai2_line",
            schema: "payments",
            table: "cash_reconciliation_matches",
            column: "bai2_line_id");

        migrationBuilder.CreateIndex(
            name: "ix_cash_recon_matches_tenant_id",
            schema: "payments",
            table: "cash_reconciliation_matches",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_suspense_entries_tenant_id",
            schema: "payments",
            table: "suspense_ledger_entries",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_suspense_entries_tenant_status",
            schema: "payments",
            table: "suspense_ledger_entries",
            columns: new[] { "tenant_id", "status" });

        migrationBuilder.CreateIndex(
            name: "IX_variance_journal_lines_cash_reconciliation_match_id",
            schema: "payments",
            table: "variance_journal_lines",
            column: "cash_reconciliation_match_id");

        migrationBuilder.CreateIndex(
            name: "ix_variance_journal_tenant_id",
            schema: "payments",
            table: "variance_journal_lines",
            column: "tenant_id");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "bai2_transaction_lines",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "suspense_ledger_entries",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "variance_journal_lines",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "bai2_statement_files",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "cash_reconciliation_matches",
            schema: "payments");

        migrationBuilder.DropColumn(
            name: "cash_reconciliation_status",
            schema: "payments",
            table: "renewal_orders");
    }
}
