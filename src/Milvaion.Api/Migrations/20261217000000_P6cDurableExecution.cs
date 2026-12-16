using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// P6c: durable execution. The checkpoints and the suspension of an occurrence, and the events kept a short while for
/// waits that start just before them.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261217000000_P6cDurableExecution")]
public partial class _20261217000000_P6cDurableExecution : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "DurableStates",
            columns: table => new
            {
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Attempt = table.Column<int>(type: "integer", nullable: false),
                Resume = table.Column<int>(type: "integer", nullable: false),
                SuspendedRun = table.Column<int>(type: "integer", nullable: true),
                SuspendedUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                WaitEvent = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                WaitCorrelation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                WaitSeq = table.Column<int>(type: "integer", nullable: true),
                Job = table.Column<string>(type: "jsonb", nullable: true),
                Checkpoints = table.Column<string>(type: "jsonb", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DurableStates", x => x.OccurrenceId);
                table.ForeignKey(name: "FK_DurableStates_JobOccurrences_OccurrenceId", column: x => x.OccurrenceId, principalTable: "JobOccurrences", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_DurableStates_SuspendedUntil", table: "DurableStates", column: "SuspendedUntil");
        migrationBuilder.CreateIndex(name: "IX_DurableStates_ProjectId_WaitEvent", table: "DurableStates", columns: new[] { "ProjectId", "WaitEvent" });

        migrationBuilder.CreateTable(
            name: "DurableEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Correlation = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                Payload = table.Column<string>(type: "jsonb", nullable: true),
                ReceivedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_DurableEvents", x => x.Id);
                table.ForeignKey(name: "FK_DurableEvents_Projects_ProjectId", column: x => x.ProjectId, principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_DurableEvents_ProjectId_Name_ReceivedAt", table: "DurableEvents", columns: new[] { "ProjectId", "Name", "ReceivedAt" });
        migrationBuilder.CreateIndex(name: "IX_DurableEvents_ReceivedAt", table: "DurableEvents", column: "ReceivedAt");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "DurableEvents");
        migrationBuilder.DropTable(name: "DurableStates");
    }
}
