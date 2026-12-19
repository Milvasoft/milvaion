using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>The AI connection of a project that is picked by default.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261219020000_DefaultAiConnection")]
public partial class _20261219020000_DefaultAiConnection : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<bool>(name: "IsDefault", table: "AiConnections", type: "boolean", nullable: false, defaultValue: false);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "IsDefault", table: "AiConnections");
}
