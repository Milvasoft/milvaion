using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203052945_AddAgentSteps : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WorkflowAgentDecisions",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                StepRunId = table.Column<Guid>(type: "uuid", nullable: false),
                Index = table.Column<int>(type: "integer", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                Approve = table.Column<bool>(type: "boolean", nullable: false),
                DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowAgentDecisions", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowAgentDecisions_StepRunId_Index",
            table: "WorkflowAgentDecisions",
            columns: new[] { "StepRunId", "Index" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WorkflowAgentDecisions");
    }
}
