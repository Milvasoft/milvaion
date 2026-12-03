using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202224105_AddWorkflowTriggers : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "WorkflowTriggers",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                WorkflowId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                TokenHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                SecretName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                ResponseTimeoutSeconds = table.Column<int>(type: "integer", nullable: true),
                RateLimitPerMinute = table.Column<int>(type: "integer", nullable: false),
                LastTriggeredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowTriggers", x => x.Id);
                table.ForeignKey(
                    name: "FK_WorkflowTriggers_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_WorkflowTriggers_Workflows_WorkflowId",
                    column: x => x.WorkflowId,
                    principalTable: "Workflows",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "WorkflowTriggerReceipts",
            columns: table => new
            {
                TriggerId = table.Column<Guid>(type: "uuid", nullable: false),
                SignatureHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_WorkflowTriggerReceipts", x => new { x.TriggerId, x.SignatureHash });
                table.ForeignKey(
                    name: "FK_WorkflowTriggerReceipts_WorkflowTriggers_TriggerId",
                    column: x => x.TriggerId,
                    principalTable: "WorkflowTriggers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggers_ProjectId",
            table: "WorkflowTriggers",
            column: "ProjectId");

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggers_TokenHash",
            table: "WorkflowTriggers",
            column: "TokenHash",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkflowTriggers_WorkflowId",
            table: "WorkflowTriggers",
            column: "WorkflowId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "WorkflowTriggerReceipts");

        migrationBuilder.DropTable(
            name: "WorkflowTriggers");
    }
}
