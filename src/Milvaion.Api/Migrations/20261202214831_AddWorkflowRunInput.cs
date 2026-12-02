using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202214831_AddWorkflowRunInput : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "ScheduleInput",
            table: "Workflows",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Input",
            table: "WorkflowRuns",
            type: "jsonb",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ScheduleInput",
            table: "Workflows");

        migrationBuilder.DropColumn(
            name: "Input",
            table: "WorkflowRuns");
    }
}
