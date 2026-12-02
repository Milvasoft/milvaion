using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202214628_AddAi : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiBudgets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                WorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                Period = table.Column<int>(type: "integer", nullable: false),
                Limit = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: false),
                Action = table.Column<int>(type: "integer", nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                LastAlertedPeriodStart = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiBudgets", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiBudgets_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AiConnections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                Provider = table.Column<int>(type: "integer", nullable: false),
                BaseUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                DefaultModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Models = table.Column<List<string>>(type: "text[]", nullable: true),
                SecretName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                InputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                OutputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiConnections", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiConnections_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AiUsages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Source = table.Column<int>(type: "integer", nullable: false),
                Operation = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                ConnectionId = table.Column<Guid>(type: "uuid", nullable: true),
                ConnectionName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                InputTokens = table.Column<long>(type: "bigint", nullable: true),
                OutputTokens = table.Column<long>(type: "bigint", nullable: true),
                InputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                OutputPricePerMillion = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                Cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowRunId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowStepId = table.Column<Guid>(type: "uuid", nullable: true),
                UserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                DedupeKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiUsages", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiUsages_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AiBudgets_ProjectId",
            table: "AiBudgets",
            column: "ProjectId");

        migrationBuilder.CreateIndex(
            name: "IX_AiConnections_ProjectId_Name",
            table: "AiConnections",
            columns: new[] { "ProjectId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_DedupeKey",
            table: "AiUsages",
            column: "DedupeKey",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_ProjectId_CreatedAt",
            table: "AiUsages",
            columns: new[] { "ProjectId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_WorkflowId_CreatedAt",
            table: "AiUsages",
            columns: new[] { "WorkflowId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiUsages_WorkflowRunId",
            table: "AiUsages",
            column: "WorkflowRunId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AiBudgets");

        migrationBuilder.DropTable(
            name: "AiConnections");

        migrationBuilder.DropTable(
            name: "AiUsages");
    }
}
