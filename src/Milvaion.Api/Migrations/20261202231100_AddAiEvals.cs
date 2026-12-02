using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Domain.JsonModels;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202231100_AddAiEvals : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "BusyBy",
            table: "AiConversations",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AiEvalDatasets",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                Cases = table.Column<List<AiEvalCase>>(type: "jsonb", nullable: true),
                Metrics = table.Column<List<AiEvalMetric>>(type: "jsonb", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiEvalDatasets", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiEvalDatasets_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AiEvalRuns",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                DatasetId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Status = table.Column<int>(type: "integer", nullable: false),
                Error = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                Variants = table.Column<List<AiEvalVariant>>(type: "jsonb", nullable: true),
                Cases = table.Column<List<AiEvalCase>>(type: "jsonb", nullable: true),
                Metrics = table.Column<List<AiEvalMetric>>(type: "jsonb", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                FinishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                HeldBy = table.Column<Guid>(type: "uuid", nullable: true),
                HeldUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiEvalRuns", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiEvalRuns_AiEvalDatasets_DatasetId",
                    column: x => x.DatasetId,
                    principalTable: "AiEvalDatasets",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_AiEvalRuns_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "AiEvalResults",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                RunId = table.Column<Guid>(type: "uuid", nullable: false),
                VariantIndex = table.Column<int>(type: "integer", nullable: false),
                CaseIndex = table.Column<int>(type: "integer", nullable: false),
                Output = table.Column<string>(type: "text", nullable: true),
                Error = table.Column<string>(type: "text", nullable: true),
                Passed = table.Column<bool>(type: "boolean", nullable: false),
                Scores = table.Column<List<AiEvalScore>>(type: "jsonb", nullable: true),
                Model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                InputTokens = table.Column<long>(type: "bigint", nullable: true),
                OutputTokens = table.Column<long>(type: "bigint", nullable: true),
                Cost = table.Column<decimal>(type: "numeric(18,6)", precision: 18, scale: 6, nullable: true),
                DurationMs = table.Column<int>(type: "integer", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiEvalResults", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiEvalResults_AiEvalRuns_RunId",
                    column: x => x.RunId,
                    principalTable: "AiEvalRuns",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AiEvalDatasets_ProjectId",
            table: "AiEvalDatasets",
            column: "ProjectId");

        migrationBuilder.CreateIndex(
            name: "IX_AiEvalResults_RunId_VariantIndex_CaseIndex",
            table: "AiEvalResults",
            columns: new[] { "RunId", "VariantIndex", "CaseIndex" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_AiEvalRuns_DatasetId_CreatedAt",
            table: "AiEvalRuns",
            columns: new[] { "DatasetId", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_AiEvalRuns_ProjectId",
            table: "AiEvalRuns",
            column: "ProjectId");

        migrationBuilder.CreateIndex(
            name: "IX_AiEvalRuns_Status",
            table: "AiEvalRuns",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AiEvalResults");

        migrationBuilder.DropTable(
            name: "AiEvalRuns");

        migrationBuilder.DropTable(
            name: "AiEvalDatasets");

        migrationBuilder.DropColumn(
            name: "BusyBy",
            table: "AiConversations");
    }
}
