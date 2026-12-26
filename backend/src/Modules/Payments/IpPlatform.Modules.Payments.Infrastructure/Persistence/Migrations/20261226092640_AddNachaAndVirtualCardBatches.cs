using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.Payments.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261226092640_AddNachaAndVirtualCardBatches : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "disbursement_batches",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                batch_number = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                rail = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                sec_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: true),
                file_date = table.Column<DateOnly>(type: "date", nullable: false),
                file_id_modifier = table.Column<char>(type: "char(1)", nullable: false),
                encrypted_file_name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                plaintext_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                ciphertext_sha256 = table.Column<string>(type: "char(64)", nullable: false),
                recipient_pgp_fingerprint = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                record_count = table.Column<int>(type: "integer", nullable: false),
                entry_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                total_debit_minor_units = table.Column<long>(type: "bigint", nullable: false),
                total_credit_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false),
                status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                ack_detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                uploaded_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                acked_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_disbursement_batches", x => x.id);
                table.CheckConstraint("ck_disbursement_batches_record_count_positive", "record_count > 0");
                table.CheckConstraint("ck_disbursement_batches_totals_non_negative", "total_debit_minor_units >= 0 AND total_credit_minor_units >= 0");
            });

        migrationBuilder.CreateTable(
            name: "disbursement_batch_items",
            schema: "payments",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                batch_id = table.Column<Guid>(type: "uuid", nullable: false),
                payment_instruction_id = table.Column<Guid>(type: "uuid", nullable: true),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                trace_number = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                sequence_number = table.Column<int>(type: "integer", nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                return_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                detail = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                amount_minor_units = table.Column<long>(type: "bigint", nullable: false),
                currency = table.Column<string>(type: "char(3)", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_disbursement_batch_items", x => x.id);
                table.CheckConstraint("ck_disbursement_batch_items_amount_positive", "amount_minor_units > 0");
                table.CheckConstraint("ck_disbursement_batch_items_seq_positive", "sequence_number > 0");
                table.ForeignKey(
                    name: "FK_disbursement_batch_items_disbursement_batches_batch_id",
                    column: x => x.batch_id,
                    principalSchema: "payments",
                    principalTable: "disbursement_batches",
                    principalColumn: "id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "ix_disbursement_batch_items_batch_id",
            schema: "payments",
            table: "disbursement_batch_items",
            column: "batch_id");

        migrationBuilder.CreateIndex(
            name: "ix_disbursement_batch_items_tenant_id",
            schema: "payments",
            table: "disbursement_batch_items",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_disbursement_batch_items_trace",
            schema: "payments",
            table: "disbursement_batch_items",
            column: "trace_number");

        migrationBuilder.CreateIndex(
            name: "ix_disbursement_batches_tenant_id",
            schema: "payments",
            table: "disbursement_batches",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ux_disbursement_batches_date_modifier",
            schema: "payments",
            table: "disbursement_batches",
            columns: new[] { "tenant_id", "rail", "file_date", "file_id_modifier" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "ux_disbursement_batches_number",
            schema: "payments",
            table: "disbursement_batches",
            column: "batch_number",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "disbursement_batch_items",
            schema: "payments");

        migrationBuilder.DropTable(
            name: "disbursement_batches",
            schema: "payments");
    }
}
