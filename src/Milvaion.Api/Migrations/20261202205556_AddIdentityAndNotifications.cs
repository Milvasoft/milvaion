using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;
using Milvaion.Domain.JsonModels;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261202205556_AddIdentityAndNotifications : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "IdentityProviders",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                Type = table.Column<byte>(type: "smallint", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Enabled = table.Column<bool>(type: "boolean", nullable: false),
                EncryptedSettings = table.Column<string>(type: "text", nullable: false),
                KeyId = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                RoleMappings = table.Column<List<IdentityProviderRoleMapping>>(type: "jsonb", nullable: true),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_IdentityProviders", x => x.Id);
            });

        migrationBuilder.CreateTable(
            name: "NotificationChannels",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<int>(type: "integer", nullable: true),
                Type = table.Column<byte>(type: "smallint", nullable: false),
                Name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                NormalizedName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                Enabled = table.Column<bool>(type: "boolean", nullable: false),
                EncryptedSettings = table.Column<string>(type: "text", nullable: false),
                KeyId = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                CreationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatorUserName = table.Column<string>(type: "text", nullable: true),
                LastModificationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                LastModifierUserName = table.Column<string>(type: "text", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_NotificationChannels", x => x.Id);
                table.ForeignKey(
                    name: "FK_NotificationChannels_Projects_ProjectId",
                    column: x => x.ProjectId,
                    principalTable: "Projects",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex(
            name: "IX_IdentityProviders_NormalizedName",
            table: "IdentityProviders",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NotificationChannels_NormalizedName",
            table: "NotificationChannels",
            column: "NormalizedName",
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_NotificationChannels_ProjectId",
            table: "NotificationChannels",
            column: "ProjectId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "IdentityProviders");

        migrationBuilder.DropTable(
            name: "NotificationChannels");
    }
}
