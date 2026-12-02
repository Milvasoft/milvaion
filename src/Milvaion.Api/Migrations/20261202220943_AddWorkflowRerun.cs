using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202220943_AddWorkflowRerun : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "RerunOfRunId",
            table: "WorkflowRuns",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ReusedFromOccurrenceId",
            table: "JobOccurrences",
            type: "uuid",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "RerunOfRunId",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ReusedFromOccurrenceId",
            table: "JobOccurrences");
    }
}
