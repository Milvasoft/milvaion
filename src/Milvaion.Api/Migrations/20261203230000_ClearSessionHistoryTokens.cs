using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Archived sessions were written with their access and refresh tokens in plain text. The archive has no use for them
/// (new rows are written without tokens), so the tokens of existing rows are removed. Data only; the model is unchanged.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration(MigrationId)]
public partial class ClearSessionHistoryTokens : Migration
{
    /// <summary>
    /// Id of this migration.
    /// </summary>
    public const string MigrationId = "20261203230000_ClearSessionHistoryTokens";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE "UserSessionHistories"
        SET "AccessToken" = NULL, "RefreshToken" = NULL
        WHERE "AccessToken" IS NOT NULL OR "RefreshToken" IS NOT NULL;
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Intentionally empty: removed tokens cannot be restored.
    }
}
