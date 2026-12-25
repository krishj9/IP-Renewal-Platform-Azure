using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace IpPlatform.Modules.OpsAudit.Infrastructure.Persistence.Migrations;

/// <inheritdoc />
public partial class _20261225172118_InitialOpsAudit : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.EnsureSchema(
            name: "ops");

        migrationBuilder.CreateTable(
            name: "audit_entries",
            schema: "ops",
            columns: table => new
            {
                id = table.Column<Guid>(type: "uuid", nullable: false),
                tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                actor_id = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                actor_role = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                action = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                entity_type = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                entity_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                before_json = table.Column<string>(type: "jsonb", nullable: true),
                after_json = table.Column<string>(type: "jsonb", nullable: false),
                reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                correlation_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                occurred_at_utc = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_audit_entries", x => x.id);
            });

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_tenant_id",
            schema: "ops",
            table: "audit_entries",
            column: "tenant_id");

        migrationBuilder.CreateIndex(
            name: "ix_audit_entries_tenant_occurred",
            schema: "ops",
            table: "audit_entries",
            columns: new[] { "tenant_id", "occurred_at_utc" },
            descending: new[] { false, true });

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION ops.prevent_audit_mutation()
            RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'ops.audit_entries is insert-only and cannot be modified or deleted.';
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER trg_audit_entries_immutable
            BEFORE UPDATE OR DELETE ON ops.audit_entries
            FOR EACH ROW
            EXECUTE FUNCTION ops.prevent_audit_mutation();
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_audit_entries_immutable ON ops.audit_entries;");
        migrationBuilder.Sql("DROP FUNCTION IF EXISTS ops.prevent_audit_mutation();");

        migrationBuilder.DropTable(
            name: "audit_entries",
            schema: "ops");
    }
}
