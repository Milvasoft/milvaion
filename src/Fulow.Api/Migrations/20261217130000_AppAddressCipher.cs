using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Keeps the token of an app's address encrypted next to its hash, so that the dashboard can show the address again.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217130000_AppAddressCipher")]
public partial class _20261217130000_AppAddressCipher : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "TokenCipher",
            table: "Apps",
            type: "text",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TokenKeyId",
            table: "Apps",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "TokenCipher", table: "Apps");
        migrationBuilder.DropColumn(name: "TokenKeyId", table: "Apps");
    }
}
