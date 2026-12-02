using Microsoft.EntityFrameworkCore.Migrations;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202220444_AddWorkflowDraft : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<WorkflowDefinition>(
            name: "DraftDefinition",
            table: "Workflows",
            type: "jsonb",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DraftDefinition",
            table: "Workflows");
    }
}
