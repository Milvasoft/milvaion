using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>The editor a message of the assistant was sent from.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261218020000_AssistantEditor")]
public partial class _20261218020000_AssistantEditor : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "Editor", table: "AiConversationMessages", type: "text", nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Editor", table: "AiConversationMessages");
    }
}
