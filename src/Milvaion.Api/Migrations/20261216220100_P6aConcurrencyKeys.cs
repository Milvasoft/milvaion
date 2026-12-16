using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// P6a: concurrency keys, run limits and shared concurrency groups for jobs and workflows, rate limit uses of jobs, and the
/// waiting list of the execution gate. Every new column is nullable, so existing jobs keep their old behaviour.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261216220100_P6aConcurrencyKeys")]
public partial class _20261216220100_P6aConcurrencyKeys : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "ConcurrencyKey", table: "ScheduledJobs", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<int>(name: "MaxConcurrentRuns", table: "ScheduledJobs", type: "integer", nullable: true);
        migrationBuilder.AddColumn<string>(name: "ConcurrencyGroup", table: "ScheduledJobs", type: "character varying(100)", maxLength: 100, nullable: true);
        migrationBuilder.AddColumn<string>(name: "RateLimits", table: "ScheduledJobs", type: "jsonb", nullable: true);

        migrationBuilder.AddColumn<string>(name: "ConcurrencyScope", table: "JobOccurrences", type: "character varying(600)", maxLength: 600, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ConcurrencyGroup", table: "JobOccurrences", type: "character varying(150)", maxLength: 150, nullable: true);
        migrationBuilder.AddColumn<string>(name: "HoldReason", table: "JobOccurrences", type: "character varying(300)", maxLength: 300, nullable: true);

        migrationBuilder.AddColumn<string>(name: "ConcurrencyKey", table: "Workflows", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ConcurrencyGroup", table: "Workflows", type: "character varying(100)", maxLength: 100, nullable: true);

        migrationBuilder.AddColumn<string>(name: "ConcurrencyKey", table: "WorkflowRuns", type: "character varying(500)", maxLength: 500, nullable: true);
        migrationBuilder.AddColumn<string>(name: "ConcurrencyGroup", table: "WorkflowRuns", type: "character varying(150)", maxLength: 150, nullable: true);

        migrationBuilder.CreateTable(
            name: "ConcurrencyLimits",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                MaxRuns = table.Column<int>(type: "integer", nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ConcurrencyLimits", x => x.Id);
                table.ForeignKey(name: "FK_ConcurrencyLimits_Projects_ProjectId", column: x => x.ProjectId, principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_ConcurrencyLimits_ProjectId_Name", table: "ConcurrencyLimits", columns: new[] { "ProjectId", "Name" }, unique: true);

        migrationBuilder.CreateTable(
            name: "HeldDispatches",
            columns: table => new
            {
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: false),
                Scope = table.Column<string>(type: "character varying(600)", maxLength: 600, nullable: true),
                GroupScope = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: true),
                Policy = table.Column<int>(type: "integer", nullable: false),
                Job = table.Column<string>(type: "jsonb", nullable: false),
                Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                ReleaseAfter = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table => table.PrimaryKey("PK_HeldDispatches", x => x.OccurrenceId));

        migrationBuilder.CreateIndex(name: "IX_HeldDispatches_ReleaseAfter", table: "HeldDispatches", column: "ReleaseAfter");
        migrationBuilder.CreateIndex(name: "IX_HeldDispatches_Scope", table: "HeldDispatches", column: "Scope");
        migrationBuilder.CreateIndex(name: "IX_HeldDispatches_GroupScope", table: "HeldDispatches", column: "GroupScope");

        // Only active runs that use the gate are indexed, so the indexes stay small however long the history grows.
        migrationBuilder.CreateIndex(name: "IX_JobOccurrences_ActiveConcurrencyScope", table: "JobOccurrences", column: "ConcurrencyScope", filter: "\"ConcurrencyScope\" IS NOT NULL AND \"Status\" IN (0, 1)")
                        .Annotation("Npgsql:CreatedConcurrently", true);
        migrationBuilder.CreateIndex(name: "IX_JobOccurrences_ActiveConcurrencyGroup", table: "JobOccurrences", column: "ConcurrencyGroup", filter: "\"ConcurrencyGroup\" IS NOT NULL AND \"Status\" IN (0, 1)")
                        .Annotation("Npgsql:CreatedConcurrently", true);
        migrationBuilder.CreateIndex(name: "IX_WorkflowRuns_RunningConcurrencyKey", table: "WorkflowRuns", columns: new[] { "WorkflowId", "ConcurrencyKey" }, filter: "\"ConcurrencyKey\" IS NOT NULL AND \"Status\" = 1")
                        .Annotation("Npgsql:CreatedConcurrently", true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_WorkflowRuns_RunningConcurrencyKey", table: "WorkflowRuns");
        migrationBuilder.DropIndex(name: "IX_JobOccurrences_ActiveConcurrencyGroup", table: "JobOccurrences");
        migrationBuilder.DropIndex(name: "IX_JobOccurrences_ActiveConcurrencyScope", table: "JobOccurrences");
        migrationBuilder.DropTable(name: "HeldDispatches");
        migrationBuilder.DropTable(name: "ConcurrencyLimits");

        migrationBuilder.DropColumn(name: "ConcurrencyGroup", table: "WorkflowRuns");
        migrationBuilder.DropColumn(name: "ConcurrencyKey", table: "WorkflowRuns");
        migrationBuilder.DropColumn(name: "ConcurrencyGroup", table: "Workflows");
        migrationBuilder.DropColumn(name: "ConcurrencyKey", table: "Workflows");
        migrationBuilder.DropColumn(name: "HoldReason", table: "JobOccurrences");
        migrationBuilder.DropColumn(name: "ConcurrencyGroup", table: "JobOccurrences");
        migrationBuilder.DropColumn(name: "ConcurrencyScope", table: "JobOccurrences");
        migrationBuilder.DropColumn(name: "RateLimits", table: "ScheduledJobs");
        migrationBuilder.DropColumn(name: "ConcurrencyGroup", table: "ScheduledJobs");
        migrationBuilder.DropColumn(name: "MaxConcurrentRuns", table: "ScheduledJobs");
        migrationBuilder.DropColumn(name: "ConcurrencyKey", table: "ScheduledJobs");
    }
}
