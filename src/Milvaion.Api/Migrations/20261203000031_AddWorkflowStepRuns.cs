using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203000031_AddWorkflowStepRuns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTime>(
            name: "ClaimExpiresAt",
            table: "WorkflowRuns",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "ClaimedBy",
            table: "WorkflowRuns",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "EvaluatedAt",
            table: "WorkflowRuns",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "NextEvaluationAt",
            table: "WorkflowRuns",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "WorkflowStepRuns",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                RunId = table.Column<Guid>(type: "uuid", nullable: false),
                StepId = table.Column<Guid>(type: "uuid", nullable: false),
                StepKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                Iteration = table.Column<int>(type: "integer", nullable: false),
                Attempt = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                Port = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Input = table.Column<string>(type: "jsonb", nullable: true),
                Output = table.Column<string>(type: "text", nullable: true),
                PayloadRef = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Error = table.Column<string>(type: "text", nullable: true),
                StartedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                EndedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                WakeAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: true),
                PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ClaimedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ClaimExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowStepRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_WorkflowStepRuns_WorkflowRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "WorkflowRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowRuns_NextEvaluationAt",
            table: "WorkflowRuns",
            column: "NextEvaluationAt",
            filter: "\"NextEvaluationAt\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowStepRuns_RunId_StepId_Iteration",
            table: "WorkflowStepRuns",
            columns: new[] { "RunId", "StepId", "Iteration" },
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WorkflowStepRuns");

        migrationBuilder.DropIndex(
            name: "IX_WorkflowRuns_NextEvaluationAt",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ClaimExpiresAt",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ClaimedBy",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "EvaluatedAt",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "NextEvaluationAt",
            table: "WorkflowRuns");
    }
}
