using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225193308_AddExceptionTickets : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "exception_tickets",
            schema: "ops",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                renewal_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                pto_transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                channel = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                category = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                priority = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                due_date = table.Column<DateOnly>(type: "date", nullable: false),
                status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                summary = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                detail = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                resolution_action = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                resolution_notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                resolved_by_actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: true),
                resolved_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                created_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_exception_tickets", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_exception_tickets_tenant_id",
            schema: "ops",
            table: "exception_tickets",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_exception_tickets_tenant_status_due",
            schema: "ops",
            table: "exception_tickets",
            columns: new[] { "tenant_id", "status", "due_date" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "exception_tickets",
            schema: "ops");
    }
}
