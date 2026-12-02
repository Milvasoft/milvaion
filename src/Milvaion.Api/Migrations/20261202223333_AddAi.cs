using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202223333_AddAi : Migration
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
            name: "AiConversations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                UserId = table.Column<int>(type: "integer", nullable: false),
                Title = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UsedTokens = table.Column<long>(type: "bigint", nullable: false),
                BusyUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiConversations", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiConversations_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
                table.ForeignKey(
                    name: "FK_AiConversations_Users_UserId",
                    column: x => x.UserId,
                    principalTable: "Users",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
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

        migrationBuilder.CreateTable(
            name: "AiConversationMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                Sequence = table.Column<int>(type: "integer", nullable: false),
                Role = table.Column<int>(type: "integer", nullable: false),
                Text = table.Column<string>(type: "text", nullable: true),
                ProviderContentType = table.Column<int>(type: "integer", nullable: true),
                ProviderContent = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiConversationMessages", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiConversationMessages_AiConversations_ConversationId",
                    column: x => x.ConversationId,
                    principalTable: "AiConversations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "AiToolCalls",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                UserId = table.Column<int>(type: "integer", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                CallId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ToolName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Arguments = table.Column<string>(type: "text", nullable: true),
                ArgumentsHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                NeedsConfirmation = table.Column<bool>(type: "boolean", nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Changes = table.Column<string>(type: "text", nullable: true),
                Result = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiToolCalls", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiToolCalls_AiConversations_ConversationId",
                    column: x => x.ConversationId,
                    principalTable: "AiConversations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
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
            name: "IX_AiConversationMessages_ConversationId_Sequence",
            table: "AiConversationMessages",
            columns: new[] { "ConversationId", "Sequence" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AiConversations_ProjectId",
            table: "AiConversations",
            column: "ProjectId");

        migrationBuilder.CreateIndex(
            name: "IX_AiConversations_UserId_ProjectId_UpdatedAt",
            table: "AiConversations",
            columns: new[] { "UserId", "ProjectId", "UpdatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiToolCalls_ConversationId",
            table: "AiToolCalls",
            column: "ConversationId");

        migrationBuilder.CreateIndex(
            name: "IX_AiToolCalls_MessageId_Position",
            table: "AiToolCalls",
            columns: new[] { "MessageId", "Position" },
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
            name: "AiConversationMessages");

        migrationBuilder.DropTable(
            name: "AiToolCalls");

        migrationBuilder.DropTable(
            name: "AiUsages");

        migrationBuilder.DropTable(
            name: "AiConversations");
    }
}
