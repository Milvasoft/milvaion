using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261210225834_AddAuditTrail : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<byte>(
            name: "ActorType",
            table: "ActivityLogs",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<long>(
            name: "ChainIndex",
            table: "ActivityLogs",
            type: "bigint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "CorrelationId",
            table: "ActivityLogs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Details",
            table: "ActivityLogs",
            type: "jsonb",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "Hash",
            table: "ActivityLogs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "IpAddress",
            table: "ActivityLogs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<byte>(
            name: "Outcome",
            table: "ActivityLogs",
            type: "smallint",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "PreviousHash",
            table: "ActivityLogs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TargetId",
            table: "ActivityLogs",
            type: "character varying(128)",
            maxLength: 128,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "TargetType",
            table: "ActivityLogs",
            type: "character varying(64)",
            maxLength: 64,
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "UserAgent",
            table: "ActivityLogs",
            type: "character varying(256)",
            maxLength: 256,
            nullable: true);

        migrationBuilder.CreateTable(
            name: "AuditForwarders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Type = table.Column<byte>(type: "smallint", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Enabled = table.Column<bool>(type: "boolean", nullable: false),
                EncryptedSettings = table.Column<string>(type: "text", nullable: false),
                KeyId = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                LastForwardedChainIndex = table.Column<long>(type: "bigint", nullable: false),
                LastSuccessAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                LastError = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                ConsecutiveFailures = table.Column<int>(type: "integer", nullable: false),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_AuditForwarders", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ActivityLogs_ChainIndex",
            table: "ActivityLogs",
            column: "ChainIndex",
            unique: true,
            filter: "\"ChainIndex\" IS NOT NULL");

        migrationBuilder.CreateIndex(
            name: "IX_ActivityLogs_Unsealed",
            table: "ActivityLogs",
            column: "Id",
            filter: "\"ChainIndex\" IS NULL");

        migrationBuilder.CreateIndex(
            name: "IX_AuditForwarders_NormalizedName",
            table: "AuditForwarders",
            column: "NormalizedName",
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "AuditForwarders");

        migrationBuilder.DropIndex(
            name: "IX_ActivityLogs_ChainIndex",
            table: "ActivityLogs");

        migrationBuilder.DropIndex(
            name: "IX_ActivityLogs_Unsealed",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "ActorType",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "ChainIndex",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "CorrelationId",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "Details",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "Hash",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "IpAddress",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "Outcome",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "PreviousHash",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "TargetId",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "TargetType",
            table: "ActivityLogs");

        migrationBuilder.DropColumn(
            name: "UserAgent",
            table: "ActivityLogs");
    }
}
