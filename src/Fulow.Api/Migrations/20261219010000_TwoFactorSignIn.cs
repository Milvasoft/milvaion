using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>Two-step sign-in with an authenticator app.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261219010000_TwoFactorSignIn")]
public partial class _20261219010000_TwoFactorSignIn : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Nothing used the column before. A stray true would ask for a code nobody has.
        migrationBuilder.Sql("""UPDATE "Users" SET "TwoFactorEnabled" = FALSE WHERE "TwoFactorEnabled";""");

        migrationBuilder.AddColumn<string>(name: "TwoFactorSecret", table: "Users", type: "character varying(512)", maxLength: 512, nullable: true);
        migrationBuilder.AddColumn<string>(name: "TwoFactorKeyId", table: "Users", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<List<string>>(name: "TwoFactorRecoveryCodes", table: "Users", type: "jsonb", nullable: true);
        migrationBuilder.AddColumn<long>(name: "TwoFactorLastStep", table: "Users", type: "bigint", nullable: false, defaultValue: 0L);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "TwoFactorSecret", table: "Users");
        migrationBuilder.DropColumn(name: "TwoFactorKeyId", table: "Users");
        migrationBuilder.DropColumn(name: "TwoFactorRecoveryCodes", table: "Users");
        migrationBuilder.DropColumn(name: "TwoFactorLastStep", table: "Users");
    }
}
