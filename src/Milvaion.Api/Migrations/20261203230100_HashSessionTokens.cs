using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// Active sessions stored their access and refresh tokens in plain text, so a database read handed out working tokens.
/// They now store the SHA-256 hash (lower case hex of the UTF-8 bytes, see <c>UserSession.HashToken</c>). Existing rows are
/// hashed in place, so signed-in users stay signed in. A value that already is a 64 character hex hash is left alone:
/// JWT access tokens contain dots and refresh tokens are base64, so neither matches by accident.
/// Data only; the model is unchanged.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration(MigrationId)]
public partial class HashSessionTokens : Migration
{
    /// <summary>
    /// Id of this migration.
    /// </summary>
    public const string MigrationId = "20261203230100_HashSessionTokens";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(HashColumnSql("AccessToken"));
        migrationBuilder.Sql(HashColumnSql("RefreshToken"));
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // A hash cannot be turned back into a token, and the previous version compares plain tokens: end the sessions.
        migrationBuilder.Sql("""DELETE FROM "UserSessions";""");
    }

    private static string HashColumnSql(string column) => $$"""
        UPDATE "UserSessions"
        SET "{{column}}" = encode(sha256(convert_to("{{column}}", 'UTF8')), 'hex')
        WHERE "{{column}}" IS NOT NULL AND "{{column}}" <> '' AND "{{column}}" !~ '^[0-9a-f]{64}$';
        """;
}
