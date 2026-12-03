using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203000709_AddAiLimits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "EstimatedCost",
            table: "AiUsages",
            type: "numeric(18,6)",
            precision: 18,
            scale: 6,
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "Total",
            table: "AiEvalRuns",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "CaseCount",
            table: "AiEvalDatasets",
            type: "integer",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<int>(
            name: "MetricCount",
            table: "AiEvalDatasets",
            type: "integer",
            nullable: false,
            defaultValue: 0);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "EstimatedCost",
            table: "AiUsages");

        migrationBuilder.DropColumn(
            name: "Total",
            table: "AiEvalRuns");

        migrationBuilder.DropColumn(
            name: "CaseCount",
            table: "AiEvalDatasets");

        migrationBuilder.DropColumn(
            name: "MetricCount",
            table: "AiEvalDatasets");
    }
}
