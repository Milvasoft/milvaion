using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>The background agent: its settings, rules, investigations and proposals.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261218000000_AgentTasks")]
public partial class _20261218000000_AgentTasks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgentSettings",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false)
                    .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                ConnectionId = table.Column<Guid>(type: "uuid", nullable: true),
                DailyLimit = table.Column<decimal>(type: "numeric(18,6)", nullable: true),
                DigestHour = table.Column<int>(type: "integer", nullable: true),
                LastDigestAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastLimitNoticeAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentSettings", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentSettings_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AgentTasks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Event = table.Column<byte>(type: "smallint", nullable: false),
                Fingerprint = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                Subject = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                Details = table.Column<string>(type: "text", nullable: true),
                Count = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<byte>(type: "smallint", nullable: false),
                ClaimedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ClaimExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                WakeAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Attempt = table.Column<int>(type: "integer", nullable: false),
                Summary = table.Column<string>(type: "text", nullable: true),
                Steps = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentTasks", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentTasks_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AgentWatches",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Event = table.Column<byte>(type: "smallint", nullable: false),
                IsEnabled = table.Column<bool>(type: "boolean", nullable: false),
                Filter = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CooldownMinutes = table.Column<int>(type: "integer", nullable: false),
                QuietFrom = table.Column<int>(type: "integer", nullable: true),
                QuietTo = table.Column<int>(type: "integer", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentWatches", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentWatches_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AgentProposals",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                TaskId = table.Column<Guid>(type: "uuid", nullable: false),
                ToolName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Arguments = table.Column<string>(type: "text", nullable: true),
                Reason = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                Status = table.Column<byte>(type: "smallint", nullable: false),
                Result = table.Column<string>(type: "text", nullable: true),
                DecidedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                DecidedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentProposals", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentProposals_AgentTasks_TaskId",
                    column: x => x.TaskId,
                    principalTable: "AgentTasks",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AgentProposals_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgentProposals_ProjectId_Status_CreatedAt",
            table: "AgentProposals",
            columns: new[] { "ProjectId", "Status", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AgentProposals_TaskId",
            table: "AgentProposals",
            column: "TaskId");

        migrationBuilder.CreateIndex(
            name: "IX_AgentSettings_ProjectId",
            table: "AgentSettings",
            column: "ProjectId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AgentTasks_ProjectId_Fingerprint_CreatedAt",
            table: "AgentTasks",
            columns: new[] { "ProjectId", "Fingerprint", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AgentTasks_Status_WakeAt",
            table: "AgentTasks",
            columns: new[] { "Status", "WakeAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AgentWatches_ProjectId_Event",
            table: "AgentWatches",
            columns: new[] { "ProjectId", "Event" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgentProposals");

        migrationBuilder.DropTable(
            name: "AgentSettings");

        migrationBuilder.DropTable(
            name: "AgentWatches");

        migrationBuilder.DropTable(
            name: "AgentTasks");
    }
}
