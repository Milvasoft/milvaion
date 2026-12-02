using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Tables of the PostgreSQL coordination store. They are used through plain SQL only and are not part of the EF model, so
/// this migration has no designer file and does not change the model snapshot.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261202230000_AddPostgresCoordination")]
public class AddPostgresCoordination : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "CoordinationEntries" (
            "Key" text PRIMARY KEY,
            "Value" text NOT NULL,
            "ExpiresAt" timestamptz NULL
        );
        CREATE INDEX "IX_CoordinationEntries_ExpiresAt" ON "CoordinationEntries" ("ExpiresAt") WHERE "ExpiresAt" IS NOT NULL;

        CREATE TABLE "CoordinationSchedule" (
            "JobId" uuid PRIMARY KEY,
            "ExecuteAt" bigint NOT NULL
        );
        CREATE INDEX "IX_CoordinationSchedule_ExecuteAt" ON "CoordinationSchedule" ("ExecuteAt");

        CREATE TABLE "CoordinationRunningJobs" ("JobId" uuid PRIMARY KEY);

        CREATE TABLE "CoordinationCounters" (
            "Name" text PRIMARY KEY,
            "Value" bigint NOT NULL
        ) WITH (fillfactor = 50);

        CREATE TABLE "CoordinationTimeline" (
            "OccurrenceId" uuid PRIMARY KEY,
            "At" timestamptz NOT NULL
        );
        CREATE INDEX "IX_CoordinationTimeline_At" ON "CoordinationTimeline" ("At");

        CREATE TABLE "CoordinationWorkers" (
            "WorkerId" text PRIMARY KEY,
            "Data" text NOT NULL,
            "RegisteredAt" timestamptz NOT NULL,
            "ExpiresAt" timestamptz NOT NULL
        );

        CREATE TABLE "CoordinationWorkerInstances" (
            "WorkerId" text NOT NULL,
            "InstanceId" text NOT NULL,
            "HostName" text NULL,
            "IpAddress" text NULL,
            "CurrentJobs" integer NOT NULL DEFAULT 0,
            "MemoryBytes" bigint NOT NULL DEFAULT 0,
            "CpuUsagePercent" double precision NOT NULL DEFAULT 0,
            "LastHeartbeat" timestamptz NOT NULL,
            "RegisteredAt" timestamptz NOT NULL,
            "ExpiresAt" timestamptz NOT NULL,
            PRIMARY KEY ("WorkerId", "InstanceId")
        );

        CREATE TABLE "CoordinationJobCounts" (
            "WorkerId" text NOT NULL,
            "InstanceId" text NOT NULL,
            "JobType" text NOT NULL,
            "Count" integer NOT NULL,
            "ExpiresAt" timestamptz NOT NULL,
            PRIMARY KEY ("WorkerId", "InstanceId", "JobType")
        );
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "CoordinationJobCounts", "CoordinationWorkerInstances", "CoordinationWorkers", "CoordinationTimeline",
                   "CoordinationCounters", "CoordinationRunningJobs", "CoordinationSchedule", "CoordinationEntries";
        """);
}
