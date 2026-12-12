using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261212120624_AddIssueTracking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FailureIssues",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                FailedOccurrenceId = table.Column<Guid>(type: "uuid", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: false),
                IssueKey = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                IssueUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                State = table.Column<byte>(type: "smallint", nullable: false),
                LastError = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_FailureIssues", x => x.Id);
                table.ForeignKey(
                    name: "FK_FailureIssues_FailedOccurrences_FailedOccurrenceId",
                    column: x => x.FailedOccurrenceId,
                    principalTable: "FailedOccurrences",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "IssueTrackerSettings",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                ConnectionId = table.Column<Guid>(type: "uuid", nullable: false),
                JiraProject = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                IssueType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Labels = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                AutoOpen = table.Column<bool>(type: "boolean", nullable: false),
                CloseTransition = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                WebhookSecretName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_IssueTrackerSettings", x => x.Id);
                table.ForeignKey(
                    name: "FK_IssueTrackerSettings_ConnectorConnections_ConnectionId",
                    column: x => x.ConnectionId,
                    principalTable: "ConnectorConnections",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_IssueTrackerSettings_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FailureIssues_FailedOccurrenceId",
            table: "FailureIssues",
            column: "FailedOccurrenceId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_FailureIssues_ProjectId_IssueKey",
            table: "FailureIssues",
            columns: new[] { "ProjectId", "IssueKey" });

        migrationBuilder.CreateIndex(
            name: "IX_FailureIssues_ProjectId_JobId_State",
            table: "FailureIssues",
            columns: new[] { "ProjectId", "JobId", "State" });

        migrationBuilder.CreateIndex(
            name: "IX_IssueTrackerSettings_ConnectionId",
            table: "IssueTrackerSettings",
            column: "ConnectionId");

        migrationBuilder.CreateIndex(
            name: "IX_IssueTrackerSettings_ProjectId",
            table: "IssueTrackerSettings",
            column: "ProjectId",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "FailureIssues");

        migrationBuilder.DropTable(
            name: "IssueTrackerSettings");
    }
}
