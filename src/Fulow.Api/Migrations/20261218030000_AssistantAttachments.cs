using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>Files attached to messages of the assistant.</summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261218030000_AssistantAttachments")]
public partial class _20261218030000_AssistantAttachments : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiConversationAttachments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                ConversationId = table.Column<Guid>(type: "uuid", nullable: false),
                MessageId = table.Column<Guid>(type: "uuid", nullable: false),
                Position = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(260)", maxLength: 260, nullable: false),
                MediaType = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                Data = table.Column<byte[]>(type: "bytea", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiConversationAttachments", x => x.Id);
                table.ForeignKey(
                    name: "FK_AiConversationAttachments_AiConversations_ConversationId",
                    column: x => x.ConversationId,
                    principalTable: "AiConversations",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_AiConversationAttachments_ConversationId", table: "AiConversationAttachments", column: "ConversationId");
        migrationBuilder.CreateIndex(name: "IX_AiConversationAttachments_MessageId_Position", table: "AiConversationAttachments", columns: ["MessageId", "Position"], unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "AiConversationAttachments");
    }
}
