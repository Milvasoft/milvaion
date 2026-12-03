using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202215657_AddWorkflowScheduling : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "DeadlineSeconds",
            table: "Workflows",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "MaxConcurrentRuns",
            table: "Workflows",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "OverlapPolicy",
            table: "Workflows",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<string>(
            name: "TimeZoneId",
            table: "Workflows",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<DateTime>(
            name: "DeadlineAlertedAt",
            table: "WorkflowRuns",
            type: "timestamp with time zone",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "DeadlineSeconds",
            table: "Workflows");

        migrationBuilder.DropColumn(
            name: "MaxConcurrentRuns",
            table: "Workflows");

        migrationBuilder.DropColumn(
            name: "OverlapPolicy",
            table: "Workflows");

        migrationBuilder.DropColumn(
            name: "TimeZoneId",
            table: "Workflows");

        migrationBuilder.DropColumn(
            name: "DeadlineAlertedAt",
            table: "WorkflowRuns");
    }
}
