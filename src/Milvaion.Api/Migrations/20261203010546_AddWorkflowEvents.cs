using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203010546_AddWorkflowEvents : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Correlation",
            table: "WorkflowStepRuns",
            type: "character varying(200)",
            maxLength: 200,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "EventName",
            table: "WorkflowStepRuns",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowStepRuns_EventName_Correlation",
            table: "WorkflowStepRuns",
            columns: new[] { "EventName", "Correlation" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_WorkflowStepRuns_EventName_Correlation",
            table: "WorkflowStepRuns");

        migrationBuilder.DropColumn(
            name: "Correlation",
            table: "WorkflowStepRuns");

        migrationBuilder.DropColumn(
            name: "EventName",
            table: "WorkflowStepRuns");
    }
}
