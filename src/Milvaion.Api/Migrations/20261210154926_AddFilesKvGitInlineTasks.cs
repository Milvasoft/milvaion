using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
/// <summary>
/// File store (<c>StoredFiles</c>), key/value store (<c>KvEntries</c>), Git sync connections and the owner columns that
/// mark a job as an inline task of a workflow step.
/// </summary>
public partial class _20261210154926_AddFilesKvGitInlineTasks : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "OwnerStepId",
            table: "ScheduledJobs",
            type: "uuid",
            nullable: true);

        migrationBuilder.AddColumn<Guid>(
            name: "OwnerWorkflowId",
            table: "ScheduledJobs",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "GitSyncConnections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                RepositoryUrl = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                Branch = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Path = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                AuthKind = table.Column<byte>(type: "smallint", nullable: false),
                SecretName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                TokenUserName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                ConflictPolicy = table.Column<byte>(type: "smallint", nullable: false),
                AllowDeletes = table.Column<bool>(type: "boolean", nullable: false),
                ScheduledSyncEnabled = table.Column<bool>(type: "boolean", nullable: false),
                ScheduledSyncIntervalMinutes = table.Column<int>(type: "integer", nullable: false),
                ScheduledSyncDryRun = table.Column<bool>(type: "boolean", nullable: false),
                NextScheduledSyncAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastSyncAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastOperation = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                LastStatus = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                LastMessage = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                LastOperationAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastCommit = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                SyncState = table.Column<Dictionary<string, string>>(type: "jsonb", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_GitSyncConnections", x => x.Id);
                table.ForeignKey(
                    name: "FK_GitSyncConnections_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "KvEntries",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Namespace = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                Value = table.Column<string>(type: "jsonb", nullable: false),
                ValueType = table.Column<byte>(type: "smallint", nullable: false),
                Size = table.Column<int>(type: "integer", nullable: false),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Version = table.Column<long>(type: "bigint", nullable: false),
                UpdatedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_KvEntries", x => x.Id);
                table.ForeignKey(
                    name: "FK_KvEntries_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "StoredFiles",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: false),
                Ref = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                Scope = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                StorageKey = table.Column<string>(type: "character varying(1024)", maxLength: 1024, nullable: false),
                Name = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                Size = table.Column<long>(type: "bigint", nullable: false),
                ContentType = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                Checksum = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                JobId = table.Column<Guid>(type: "uuid", nullable: true),
                OccurrenceId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowRunId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkflowStepId = table.Column<Guid>(type: "uuid", nullable: true),
                WorkerId = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_StoredFiles", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ScheduledJobs_OwnerWorkflowId",
            table: "ScheduledJobs",
            column: "OwnerWorkflowId",
            filter: "\"OwnerWorkflowId\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_GitSyncConnections_ProjectId",
            table: "GitSyncConnections",
            column: "ProjectId",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_KvEntries_ExpiresAt",
            table: "KvEntries",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_KvEntries_ProjectId_Namespace_Key",
            table: "KvEntries",
            columns: new[] { "ProjectId", "Namespace", "Key" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_StoredFiles_ExpiresAt",
            table: "StoredFiles",
            column: "ExpiresAt");

        migrationBuilder.CreateIndex(
            name: "IX_StoredFiles_ProjectId_OccurrenceId",
            table: "StoredFiles",
            columns: new[] { "ProjectId", "OccurrenceId" });

        migrationBuilder.CreateIndex(
            name: "IX_StoredFiles_ProjectId_WorkflowRunId",
            table: "StoredFiles",
            columns: new[] { "ProjectId", "WorkflowRunId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "GitSyncConnections");

        migrationBuilder.DropTable(
            name: "KvEntries");

        migrationBuilder.DropTable(
            name: "StoredFiles");

        migrationBuilder.DropIndex(
            name: "IX_ScheduledJobs_OwnerWorkflowId",
            table: "ScheduledJobs");

        migrationBuilder.DropColumn(
            name: "OwnerStepId",
            table: "ScheduledJobs");

        migrationBuilder.DropColumn(
            name: "OwnerWorkflowId",
            table: "ScheduledJobs");
    }
}
