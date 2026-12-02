using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Milvaion.Api.Migrations;

/// <summary>
/// The first database initialisation attached the prevent_seed_modification trigger (rows with Id &lt; 21 cannot be changed)
/// to every table with an identity key, whether or not that table has seed data. Only the tables seeded by
/// <c>DatabaseMigrator</c> keep it now; the same list is used by create_triggers.sql for new installations.
/// </summary>
public partial class _20261202125222_LimitSeedProtectionToSeededTables : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $$
        DECLARE
            r RECORD;
        BEGIN
            FOR r IN (
                SELECT DISTINCT c.relname AS table_name
                FROM pg_trigger t
                JOIN pg_class c ON c.oid = t.tgrelid
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public'
                  AND t.tgname = 'prevent_seed_modification_trigger'
                  AND c.relname NOT IN ('Permissions', 'Roles', 'RolePermissionRelations', 'UserRoleRelations', 'Languages',
                                        'MenuGroups', 'MenuGroupTranslations', 'MenuItems', 'MenuItemTranslations',
                                        'Pages', 'PageActions', 'PageActionTranslations')
            ) LOOP
                EXECUTE format('DROP TRIGGER IF EXISTS prevent_seed_modification_trigger ON %I;', r.table_name);
            END LOOP;
        END $$;
        """);

    /// <inheritdoc />
    /// <remarks>Intentionally empty: putting the trigger back on tables without seed data would reintroduce the bug.</remarks>
    protected override void Down(MigrationBuilder migrationBuilder)
    {
    }
}
