using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Fulow.Infrastructure.Persistence.Context;

#nullable disable

namespace Fulow.Api.Migrations;

/// <summary>
/// Renames the API key tables of a database created before the product was called Fulow. A new database already has
/// the new names, so every step runs only when the old table is there.
/// </summary>
[DbContext(typeof(FulowDbContext))]
[Migration("20261217050000_RenameToFulow")]
public partial class _20261217050000_RenameToFulow : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$
        BEGIN
            IF to_regclass('public."MilvaionApiKeys"') IS NOT NULL THEN
                ALTER TABLE "MilvaionApiKeys" RENAME TO "FulowApiKeys";
                ALTER TABLE "FulowApiKeys" RENAME CONSTRAINT "PK_MilvaionApiKeys" TO "PK_FulowApiKeys";
                ALTER TABLE "FulowApiKeys" RENAME CONSTRAINT "FK_MilvaionApiKeys_Projects_ProjectId" TO "FK_FulowApiKeys_Projects_ProjectId";
                ALTER INDEX "IX_MilvaionApiKeys_ProjectId" RENAME TO "IX_FulowApiKeys_ProjectId";
            END IF;

            IF to_regclass('public."MilvaionApiKeyPermissionRelations"') IS NOT NULL THEN
                ALTER TABLE "MilvaionApiKeyPermissionRelations" RENAME TO "FulowApiKeyPermissionRelations";
                ALTER TABLE "FulowApiKeyPermissionRelations" RENAME COLUMN "MilvaionApiKeyId" TO "FulowApiKeyId";
                ALTER TABLE "FulowApiKeyPermissionRelations" RENAME CONSTRAINT "PK_MilvaionApiKeyPermissionRelations" TO "PK_FulowApiKeyPermissionRelations";
                ALTER TABLE "FulowApiKeyPermissionRelations" RENAME CONSTRAINT "FK_MilvaionApiKeyPermissionRelations_MilvaionApiKeys_MilvaionA~" TO "FK_FulowApiKeyPermissionRelations_FulowApiKeys_FulowA~";
                ALTER TABLE "FulowApiKeyPermissionRelations" RENAME CONSTRAINT "FK_MilvaionApiKeyPermissionRelations_Permissions_PermissionId" TO "FK_FulowApiKeyPermissionRelations_Permissions_PermissionId";
                ALTER INDEX "IX_MilvaionApiKeyPermissionRelations_MilvaionApiKeyId" RENAME TO "IX_FulowApiKeyPermissionRelations_FulowApiKeyId";
                ALTER INDEX "IX_MilvaionApiKeyPermissionRelations_PermissionId" RENAME TO "IX_FulowApiKeyPermissionRelations_PermissionId";
            END IF;
        END $$;
        """);

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
