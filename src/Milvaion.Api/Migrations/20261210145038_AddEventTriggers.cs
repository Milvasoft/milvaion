using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Event triggers: a workflow trigger gets a kind (webhook, flow, polling, mail, queue, file), its settings and the state
/// the event trigger service keeps; the events it handled are kept in <c>WorkflowTriggerFirings</c>; a run records the
/// trigger that started it and how many flow triggers led to it.
/// </summary>
public partial class _20261210145038_AddEventTriggers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "TokenHash",
            table: "WorkflowTriggers",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(64)",
            oldMaxLength: 64);

        migrationBuilder.AddColumn<string>(
            name: "Config",
            table: "WorkflowTriggers",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "FireCount",
            table: "WorkflowTriggers",
            type: "bigint",
            nullable: false,
            defaultValue: 0L);

        migrationBuilder.AddColumn<byte>(
            name: "Kind",
            table: "WorkflowTriggers",
            type: "smallint",
            nullable: false,
            defaultValue: (byte)0);

        migrationBuilder.AddColumn<DateTime>(
            name: "LastCheckedAt",
            table: "WorkflowTriggers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LastError",
            table: "WorkflowTriggers",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "LastErrorAt",
            table: "WorkflowTriggers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "LeaseExpiresAt",
            table: "WorkflowTriggers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "LeasedBy",
            table: "WorkflowTriggers",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "NextCheckAt",
            table: "WorkflowTriggers",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "RuntimeState",
            table: "WorkflowTriggers",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "SourceId",
            table: "WorkflowTriggers",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Watermark",
            table: "WorkflowTriggers",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "TriggerDepth",
            table: "WorkflowRuns",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<Guid>(
            name: "TriggerId",
            table: "WorkflowRuns",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "WorkflowTriggerFirings",
            columns: table => new
            {
                TriggerId = table.Column<Guid>(type: "uuid", nullable: false),
                Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                FiredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                SeenAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                RunId = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowTriggerFirings", x => new { x.TriggerId, x.Key });
                table.ForeignKey(
                    name: "FK_WorkflowTriggerFirings_WorkflowTriggers_TriggerId",
                    column: x => x.TriggerId,
                    principalTable: "WorkflowTriggers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggers_Kind_NextCheckAt",
            table: "WorkflowTriggers",
            columns: new[] { "Kind", "NextCheckAt" });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggers_Kind_SourceId",
            table: "WorkflowTriggers",
            columns: new[] { "Kind", "SourceId" });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggerFirings_TriggerId_FiredAt",
            table: "WorkflowTriggerFirings",
            columns: new[] { "TriggerId", "FiredAt" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Only webhooks have a token; the other kinds cannot be kept once it is required again.
        migrationBuilder.Sql("""DELETE FROM "WorkflowTriggers" WHERE "Kind" <> 0;""");

        migrationBuilder.DropTable(
            name: "WorkflowTriggerFirings");

        migrationBuilder.DropIndex(
            name: "IX_WorkflowTriggers_Kind_NextCheckAt",
            table: "WorkflowTriggers");

        migrationBuilder.DropIndex(
            name: "IX_WorkflowTriggers_Kind_SourceId",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "Config",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "FireCount",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "Kind",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "LastCheckedAt",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "LastError",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "LastErrorAt",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "LeaseExpiresAt",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "LeasedBy",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "NextCheckAt",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "RuntimeState",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "SourceId",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "Watermark",
            table: "WorkflowTriggers");

        migrationBuilder.DropColumn(
            name: "TriggerDepth",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "TriggerId",
            table: "WorkflowRuns");

        migrationBuilder.AlterColumn<string>(
            name: "TokenHash",
            table: "WorkflowTriggers",
            type: "character varying(64)",
            maxLength: 64,
            nullable: false,
            defaultValue: "",
            oldClrType: typeof(string),
            oldType: "character varying(64)",
            oldMaxLength: 64,
            oldNullable: true);
    }
}
