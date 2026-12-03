using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203013009_AddWorkflowApprovals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "NodeType",
            table: "WorkflowStepRuns",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.CreateTable(
            name: "WorkflowApprovalTokens",
            columns: table => new
            {
                TokenId = table.Column<Guid>(type: "uuid", nullable: false),
                ApprovalId = table.Column<Guid>(type: "uuid", nullable: false),
                UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowApprovalTokens", x => x.TokenId);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WorkflowApprovalTokens");

        migrationBuilder.DropColumn(
            name: "NodeType",
            table: "WorkflowStepRuns");
    }
}
