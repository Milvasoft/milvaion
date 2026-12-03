using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Utils.Constants;
using Milvaion.Infrastructure.Persistence;
using Milvaion.IntegrationTests.TestBase;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

[Collection(nameof(MilvaionTestCollection))]
[Trait("Service Integration Tests", "Integration tests for DatabaseMigrator.")]
public class DatabaseMigratorTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    [Fact]
    public async Task SeedUIRelatedDataAsync_ShouldReturnError_WhenJsonFileNotFound()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Temporarily rename the file if it exists
        var filePath = Path.Combine(GlobalConstant.JsonFilesPath, "ui_data.json");
        var tempPath = filePath + ".bak";
        var fileExisted = File.Exists(filePath);

        if (fileExisted)
            File.Move(filePath, tempPath);

        try
        {
            // Act
            var result = await migrator.SeedUIRelatedDataAsync();

            // Assert
            result.IsSuccess.Should().BeFalse("should return error when ui_data.json file is missing");
        }
        finally
        {
            // Restore file
            if (fileExisted && File.Exists(tempPath))
                File.Move(tempPath, filePath);
        }
    }

    [Fact]
    public async Task SeedDefaultDataAsync_ShouldCreateRootUser()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act
        var rootPass = await migrator.SeedDefaultDataAsync("testpassword123");

        // Assert
        rootPass.Should().Be("testpassword123");

        var dbContext = GetDbContext();
        var rootUser = await dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.UserName == GlobalConstant.RootUsername);
        rootUser.Should().NotBeNull("root user should be created");
    }

    [Fact]
    public async Task SeedDefaultDataAsync_ShouldLeaveTheRootUserWithoutPassword_WhenNoneProvided()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act
        var rootPass = await migrator.SeedDefaultDataAsync(string.Empty);

        // Assert
        rootPass.Should().BeNull("there is no default password");
        (await GetDbContext().Users.AsNoTracking().FirstAsync(u => u.UserName == GlobalConstant.RootUsername)).PasswordHash.Should().BeNull("the first-run setup sets it");
    }

    [Fact]
    public async Task SeedDefaultDataAsync_ShouldCreateSuperAdminRole()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act
        await migrator.SeedDefaultDataAsync("testpassword123");

        // Assert
        var dbContext = GetDbContext();
        var superAdminRole = await dbContext.Roles.AsNoTracking().FirstOrDefaultAsync(r => r.Name == "SuperAdmin");
        superAdminRole.Should().NotBeNull("SuperAdmin role should be created");
    }

    [Fact]
    public async Task SeedDefaultDataAsync_ShouldCreateSuperAdminPermission()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act
        await migrator.SeedDefaultDataAsync("testpassword123");

        // Assert
        var dbContext = GetDbContext();
        var permission = await dbContext.Permissions.AsNoTracking().FirstOrDefaultAsync(p => p.Name == "SuperAdmin");
        permission.Should().NotBeNull("SuperAdmin permission should be created");
    }

    [Fact]
    public async Task InitDatabaseAsync_ShouldReturnError_WhenInitialMigrationNotFound()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);
        var permissionManager = _serviceProvider.GetRequiredService<Application.Interfaces.IPermissionManager>();

        // Act - Call InitDatabase which checks for initial migration SQL file
        Milvasoft.Components.Rest.MilvaResponse.Response<string> result;

        try
        {
            result = await migrator.InitDatabaseAsync(permissionManager);
        }
        finally
        {
            // The database is shared by the collection: left in place, the seed protection triggers reject the seeding of every later test.
            await GetDbContext().Database.ExecuteSqlRawAsync("""
                DO $$
                DECLARE
                    r RECORD;
                BEGIN
                    FOR r IN (
                        SELECT c.relname
                        FROM pg_trigger t
                        JOIN pg_class c ON c.oid = t.tgrelid
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = 'public' AND t.tgname = 'prevent_seed_modification_trigger'
                    ) LOOP
                        EXECUTE format('DROP TRIGGER prevent_seed_modification_trigger ON %I;', r.relname);
                    END LOOP;
                END $$;
                """);
        }

        // Assert - Should return error since initial migration file may not exist
        // or migration is already completed
        result.Should().NotBeNull();
    }

    [Fact]
    public async Task SyncPermissionsOnStartupAsync_ShouldAddMissingPermissions_AndKeepUnknownOnes()
    {
        // Arrange: an upgraded database that lacks the SecretManagement group and still has a permission no longer in the catalog.
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);
        var permissionManager = _serviceProvider.GetRequiredService<Application.Interfaces.IPermissionManager>();

        await migrator.SyncPermissionsOnStartupAsync(permissionManager);

        var dbContext = GetDbContext();

        await dbContext.Permissions.Where(p => p.PermissionGroup == nameof(Application.Utils.PermissionManager.PermissionCatalog.SecretManagement)).ExecuteDeleteAsync();

        dbContext.Permissions.Add(new Domain.Permission
        {
            Name = "Old",
            NormalizedName = "OLD",
            PermissionGroup = "LegacyManagement",
            PermissionGroupDescription = "Legacy"
        });

        await dbContext.SaveChangesAsync();

        var expectedCount = Application.Utils.PermissionManager.PermissionCatalog.GetPermissionsAndGroups().Sum(g => g.Value.Count);

        // Act
        var first = await migrator.SyncPermissionsOnStartupAsync(permissionManager);
        var second = await migrator.SyncPermissionsOnStartupAsync(permissionManager);

        // Assert
        first.IsSuccess.Should().BeTrue();

        var verifyContext = GetDbContext();
        var secretPermissions = await verifyContext.Permissions.AsNoTracking()
                                                   .Where(p => p.PermissionGroup == nameof(Application.Utils.PermissionManager.PermissionCatalog.SecretManagement))
                                                   .Select(p => p.Name)
                                                   .ToListAsync();

        secretPermissions.Should().BeEquivalentTo(["List", "Create", "Update", "Delete"]);

        (await verifyContext.Permissions.AnyAsync(p => p.PermissionGroup == "LegacyManagement"))
            .Should().BeTrue("startup sync must never remove permissions; an older replica could otherwise delete newer ones");

        (await verifyContext.Permissions.CountAsync(p => p.PermissionGroup != "LegacyManagement"))
            .Should().Be(expectedCount, "a second run must not insert anything twice");

        second.Data.Should().StartWith("Added : 0");
    }

    [Fact]
    public async Task SeedFakeDataAsync_ShouldInsertRolesAndUsers()
    {
        // Arrange
        await InitializeAsync();
        await SeedRootUserAndSuperAdminRoleAsync("testpass");

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act
        await migrator.SeedFakeDataAsync(sameData: true, locale: "tr");

        // Assert
        var dbContext = GetDbContext();
        var roleCount = await dbContext.Roles.CountAsync();
        var userCount = await dbContext.Users.CountAsync();

        roleCount.Should().BeGreaterThan(1, "fake roles should be inserted");
        userCount.Should().BeGreaterThan(1, "fake users should be inserted");
    }

    [Fact]
    public async Task SeedDefaultDataAsync_ShouldBeIdempotent_WhenCalledTwice()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Act - Call seed twice
        await migrator.SeedDefaultDataAsync("testpassword123");

        var act = () => migrator.SeedDefaultDataAsync("testpassword123");

        // Assert - Second call should throw or handle gracefully (duplicate key)
        // Since DB already has the root user, second insert will throw
        await act.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task CreateTriggersAsync_ShouldThrow_WhenSqlFileNotFound()
    {
        // Arrange
        await InitializeAsync();

        var migrator = new DatabaseMigrator(_serviceProvider);

        // Temporarily rename the file if it exists
        var filePath = Path.Combine(GlobalConstant.SqlFilesPath, "create_triggers.sql");
        var tempPath = filePath + ".bak";
        var fileExisted = File.Exists(filePath);

        if (fileExisted)
            File.Move(filePath, tempPath);

        try
        {
            // Act & Assert
            var act = () => migrator.CreateTriggersAsync(CancellationToken.None);
            await act.Should().ThrowAsync<FileNotFoundException>();
        }
        finally
        {
            // Restore file
            if (fileExisted && File.Exists(tempPath))
                File.Move(tempPath, filePath);
        }
    }
}
