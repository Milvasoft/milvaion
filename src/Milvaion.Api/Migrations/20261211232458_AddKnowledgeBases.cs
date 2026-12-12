using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261211232458_AddKnowledgeBases : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "AgentMemoryMessages",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                WorkflowId = table.Column<Guid>(type: "uuid", nullable: false),
                ConversationKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                FromAgent = table.Column<bool>(type: "boolean", nullable: false),
                Text = table.Column<string>(type: "text", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AgentMemoryMessages", x => x.Id);
                table.ForeignKey(
                    name: "FK_AgentMemoryMessages_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeBases",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                ConnectionName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                EmbeddingModel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Dimensions = table.Column<int>(type: "integer", nullable: true),
                ChunkSize = table.Column<int>(type: "integer", nullable: false),
                ChunkOverlap = table.Column<int>(type: "integer", nullable: false),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeBases", x => x.Id);
                table.ForeignKey(
                    name: "FK_KnowledgeBases_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeDocuments",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: false),
                Name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                Source = table.Column<int>(type: "integer", nullable: false),
                FileRef = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                Text = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                Error = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                ChunkCount = table.Column<int>(type: "integer", nullable: false),
                CharacterCount = table.Column<int>(type: "integer", nullable: false),
                Attempts = table.Column<int>(type: "integer", nullable: false),
                NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeDocuments", x => x.Id);
                table.ForeignKey(
                    name: "FK_KnowledgeDocuments_KnowledgeBases_KnowledgeBaseId",
                    column: x => x.KnowledgeBaseId,
                    principalTable: "KnowledgeBases",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateTable(
            name: "KnowledgeChunks",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                KnowledgeBaseId = table.Column<Guid>(type: "uuid", nullable: false),
                DocumentId = table.Column<Guid>(type: "uuid", nullable: false),
                Index = table.Column<int>(type: "integer", nullable: false),
                Text = table.Column<string>(type: "text", nullable: false),
                Embedding = table.Column<float[]>(type: "real[]", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KnowledgeChunks", x => x.Id);
                table.ForeignKey(
                    name: "FK_KnowledgeChunks_KnowledgeDocuments_DocumentId",
                    column: x => x.DocumentId,
                    principalTable: "KnowledgeDocuments",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_AgentMemoryMessages_CreatedAt",
            table: "AgentMemoryMessages",
            column: "CreatedAt");

        migrationBuilder.CreateIndex(
            name: "IX_AgentMemoryMessages_ProjectId_WorkflowId_ConversationKey_Cr~",
            table: "AgentMemoryMessages",
            columns: new[] { "ProjectId", "WorkflowId", "ConversationKey", "CreatedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeBases_ProjectId_Name",
            table: "KnowledgeBases",
            columns: new[] { "ProjectId", "Name" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeChunks_DocumentId",
            table: "KnowledgeChunks",
            column: "DocumentId");

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeChunks_KnowledgeBaseId",
            table: "KnowledgeChunks",
            column: "KnowledgeBaseId");

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_KnowledgeBaseId_Name",
            table: "KnowledgeDocuments",
            columns: new[] { "KnowledgeBaseId", "Name" });

        migrationBuilder.CreateIndex(
            name: "IX_KnowledgeDocuments_Status",
            table: "KnowledgeDocuments",
            column: "Status");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AgentMemoryMessages");

        migrationBuilder.DropTable(
            name: "KnowledgeChunks");

        migrationBuilder.DropTable(
            name: "KnowledgeDocuments");

        migrationBuilder.DropTable(
            name: "KnowledgeBases");
    }
}
