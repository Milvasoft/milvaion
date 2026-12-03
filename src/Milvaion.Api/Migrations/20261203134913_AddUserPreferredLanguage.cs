using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <inheritdoc />
public partial class _20261203134913_AddUserPreferredLanguage : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PreferredLanguage",
            table: "Users",
            type: "character varying(16)",
            maxLength: 16,
            nullable: true);

        // Japanese and Simplified Chinese now have translations. The library seed named Chinese with the obsolete
        // "zh-CHS" code and Japanese as "日本人" (a Japanese person). The default row is left alone: it only decides
        // which translation of multi-language content is the fallback, and changing it would change existing output.
        migrationBuilder.Sql("""
            UPDATE "Languages" SET "Code" = 'zh-CN', "Name" = '简体中文', "Supported" = true WHERE "Code" = 'zh-CHS';
            UPDATE "Languages" SET "Name" = '日本語', "Supported" = true WHERE "Code" = 'ja-JP';
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PreferredLanguage",
            table: "Users");

        migrationBuilder.Sql("""
            UPDATE "Languages" SET "Code" = 'zh-CHS', "Name" = '中文', "Supported" = false WHERE "Code" = 'zh-CN';
            UPDATE "Languages" SET "Name" = '日本人', "Supported" = false WHERE "Code" = 'ja-JP';
            """);
    }
}
