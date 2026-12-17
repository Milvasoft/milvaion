using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// The assistant's pre-layer: a user's message keeps the request as it was written out.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217230000_AiConversationUnderstood")]
public partial class _20261217230000_AiConversationUnderstood : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
        => migrationBuilder.AddColumn<string>(name: "Understood", table: "AiConversationMessages", type: "character varying(2000)", maxLength: 2000, nullable: true);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
        => migrationBuilder.DropColumn(name: "Understood", table: "AiConversationMessages");
}
