using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Fulow.Infrastructure.Persistence.Context;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Hash of the first-run setup token. Used through plain SQL only, see <see cref="AddPostgresCoordination"/>.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261203010300_AddSetupToken")]
public class AddSetupToken : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "SetupToken" (
            "Id" integer PRIMARY KEY DEFAULT 1 CHECK ("Id" = 1),
            "TokenHash" text NOT NULL,
            "CreatedAt" timestamptz NOT NULL DEFAULT clock_timestamp()
        );
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""DROP TABLE "SetupToken";""");
}
