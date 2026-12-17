using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>What the model of an AI connection can do, and the connection for the assistant's quick steps.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261218010000_AiModelProfiles")]
public partial class _20261218010000_AiModelProfiles : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "ContextWindow", table: "AiConnections", type: "integer", nullable: true);
        migrationBuilder.AddColumn<int>(name: "MaxTools", table: "AiConnections", type: "integer", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "SmallModel", table: "AiConnections", type: "boolean", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "JsonToolCalls", table: "AiConnections", type: "boolean", nullable: true);
        migrationBuilder.AddColumn<bool>(name: "UseForQuickSteps", table: "AiConnections", type: "boolean", nullable: false, defaultValue: false);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ContextWindow", table: "AiConnections");
        migrationBuilder.DropColumn(name: "MaxTools", table: "AiConnections");
        migrationBuilder.DropColumn(name: "SmallModel", table: "AiConnections");
        migrationBuilder.DropColumn(name: "JsonToolCalls", table: "AiConnections");
        migrationBuilder.DropColumn(name: "UseForQuickSteps", table: "AiConnections");
    }
}
