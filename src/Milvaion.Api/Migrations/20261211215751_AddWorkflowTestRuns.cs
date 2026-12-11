using Microsoft.EntityFrameworkCore.Migrations;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261211215751_AddWorkflowTestRuns : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsTest",
            table: "WorkflowRuns",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<WorkflowDefinition>(
            name: "TestDefinition",
            table: "WorkflowRuns",
            type: "jsonb",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "IsTest",
            table: "WorkflowRuns");

        migrationBuilder.DropColumn(
            name: "TestDefinition",
            table: "WorkflowRuns");
    }
}
