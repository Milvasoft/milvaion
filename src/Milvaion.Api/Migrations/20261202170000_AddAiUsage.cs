using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202170000_AddAiUsage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiUsages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Source = table.Column<int>(type: "integer", nullable: false),
                Operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                ConnectionId = table.Column<Guid>(type: "uuid", nullable: true),
                ConnectionName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                InputTokens = table.Column<long>(type: "bigint", nullable: true),
                OutputTokens = table.Column<long>(type: "bigint", nullable: true),
                InputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                OutputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                Cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowRunId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowStepId = table.Column<Guid>(type: "uuid", nullable: true),
                UserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                DedupeKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiUsages", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiUsages_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_DedupeKey",
            table: "AiUsages",
            column: "DedupeKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_ProjectId_CreatedAt",
            table: "AiUsages",
            columns: new[] { "ProjectId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_WorkflowId_CreatedAt",
            table: "AiUsages",
            columns: new[] { "WorkflowId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_WorkflowRunId",
            table: "AiUsages",
            column: "WorkflowRunId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AiUsages");
    }
}
