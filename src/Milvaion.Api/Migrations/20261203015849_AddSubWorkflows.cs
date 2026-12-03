using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203015849_AddSubWorkflows : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ChildRunId",
            table: "WorkflowStepRuns",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Depth",
            table: "WorkflowRuns",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "ParentIteration",
            table: "WorkflowRuns",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ParentRunId",
            table: "WorkflowRuns",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "ParentStepId",
            table: "WorkflowRuns",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowRuns_ParentRunId",
            table: "WorkflowRuns",
            column: "ParentRunId",
            filter: "\"ParentRunId\" IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_WorkflowRuns_ParentRunId",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ChildRunId",
            table: "WorkflowStepRuns");

        migrationBuilder.DropColumn(
            name: "Depth",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ParentIteration",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ParentRunId",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "ParentStepId",
            table: "WorkflowRuns");
    }
}
