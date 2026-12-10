using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Infrastructure.Persistence.Context;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// French now has translations. The library seed already has a fr-FR row, so it is only marked as supported and given
/// its own name. Data only; the model is unchanged.
/// </summary>
[DbContext(typeof(MilvaionDbContext))]
[Migration(MigrationId)]
public partial class SupportFrench : Migration
{
    /// <summary>
    /// Id of this migration.
    /// </summary>
    public const string MigrationId = "20261210120000_SupportFrench";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE "Languages" SET "Name" = 'Français', "Supported" = true WHERE "Code" = 'fr-FR';
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        UPDATE "Languages" SET "Supported" = false WHERE "Code" = 'fr-FR';
        """);
}
