using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Long conversations of the assistant: a summary message names the last message it covers, and a conversation keeps the
/// tools the model loaded.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217210000_AiConversationSummary")]
public partial class _20261217210000_AiConversationSummary : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(name: "SummaryUpTo", table: "AiConversationMessages", type: "integer", nullable: true);
        migrationBuilder.AddColumn<string>(name: "LoadedTools", table: "AiConversations", type: "character varying(4000)", maxLength: 4000, nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "SummaryUpTo", table: "AiConversationMessages");
        migrationBuilder.DropColumn(name: "LoadedTools", table: "AiConversations");
    }
}
