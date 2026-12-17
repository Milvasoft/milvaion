using Fulow.Infrastructure.Persistence.Context;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// What the assistant remembers between conversations, per user or for the whole project.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217220000_AiMemories")]
public partial class _20261217220000_AiMemories : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AiMemories",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                UserId = table.Column<int>(type: "integer", nullable: true),
                Topic = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                Text = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                SavedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ConversationId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                LastUsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AiMemories", x => x.Id);
                table.ForeignKey(name: "FK_AiMemories_Projects_ProjectId", column: x => x.ProjectId, principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey(name: "FK_AiMemories_Users_UserId", column: x => x.UserId, principalTable: "Users", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(name: "IX_AiMemories_ProjectId_UserId_UpdatedAt", table: "AiMemories", columns: ["ProjectId", "UserId", "UpdatedAt"]);
        migrationBuilder.CreateIndex(name: "IX_AiMemories_UserId", table: "AiMemories", column: "UserId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "AiMemories");
}
