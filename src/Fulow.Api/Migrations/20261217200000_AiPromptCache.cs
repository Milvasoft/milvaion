using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Prompt cache: the cache prices of a connection, the cached tokens and prices of a usage record, and the page a message
/// of the assistant was sent from (kept with the message, so the conversation reads the same in every call).
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217200000_AiPromptCache")]
public partial class _20261217200000_AiPromptCache : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(name: "CachedInputPricePerMillion", table: "AiConnections", type: "numeric(18,6)", precision: 18, scale: 6, nullable: true);
        migrationBuilder.AddColumn<decimal>(name: "CacheWritePricePerMillion", table: "AiConnections", type: "numeric(18,6)", precision: 18, scale: 6, nullable: true);

        migrationBuilder.AddColumn<string>(name: "PromptHash", table: "AiConversations", type: "character varying(64)", maxLength: 64, nullable: true);
        migrationBuilder.AddColumn<string>(name: "Page", table: "AiConversationMessages", type: "character varying(300)", maxLength: 300, nullable: true);

        migrationBuilder.AddColumn<long>(name: "CacheReadTokens", table: "AiUsages", type: "bigint", nullable: true);
        migrationBuilder.AddColumn<long>(name: "CacheWriteTokens", table: "AiUsages", type: "bigint", nullable: true);
        migrationBuilder.AddColumn<decimal>(name: "CacheReadPricePerMillion", table: "AiUsages", type: "numeric(18,6)", precision: 18, scale: 6, nullable: true);
        migrationBuilder.AddColumn<decimal>(name: "CacheWritePricePerMillion", table: "AiUsages", type: "numeric(18,6)", precision: 18, scale: 6, nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CachedInputPricePerMillion", table: "AiConnections");
        migrationBuilder.DropColumn(name: "CacheWritePricePerMillion", table: "AiConnections");
        migrationBuilder.DropColumn(name: "PromptHash", table: "AiConversations");
        migrationBuilder.DropColumn(name: "Page", table: "AiConversationMessages");
        migrationBuilder.DropColumn(name: "CacheReadTokens", table: "AiUsages");
        migrationBuilder.DropColumn(name: "CacheWriteTokens", table: "AiUsages");
        migrationBuilder.DropColumn(name: "CacheReadPricePerMillion", table: "AiUsages");
        migrationBuilder.DropColumn(name: "CacheWritePricePerMillion", table: "AiUsages");
    }
}
