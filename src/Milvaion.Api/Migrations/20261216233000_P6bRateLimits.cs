using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// P6b: named rate limits of a project, and the table that counts their units when Milvaion runs without Redis.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration("20261216233000_P6bRateLimits")]
public partial class _20261216233000_P6bRateLimits : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "RateLimits",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Limit = table.Column<int>(type: "integer", nullable: false),
                Window = table.Column<int>(type: "integer", nullable: false),
                PerKey = table.Column<bool>(type: "boolean", nullable: false),
                Description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_RateLimits", x => x.Id);
                table.ForeignKey(name: "FK_RateLimits_Projects_ProjectId", column: x => x.ProjectId, principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_RateLimits_ProjectId_Name", table: "RateLimits", columns: new[] { "ProjectId", "Name" }, unique: true);

        // Counters of the PostgreSQL coordination store; not part of the EF model, like "CoordinationEntries".
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS "RateLimitCounters" (
                "Counter" text NOT NULL PRIMARY KEY,
                "ProjectId" integer NOT NULL,
                "Name" character varying(100) NOT NULL,
                "Key" text NULL,
                "WindowStart" timestamp with time zone NOT NULL,
                "Used" integer NOT NULL
            );
            CREATE INDEX IF NOT EXISTS "IX_RateLimitCounters_ProjectId_Name_WindowStart" ON "RateLimitCounters" ("ProjectId", "Name", "WindowStart");
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""DROP TABLE IF EXISTS "RateLimitCounters";""");
        migrationBuilder.DropTable(name: "RateLimits");
    }
}
