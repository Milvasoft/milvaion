using Microsoft.EntityFrameworkCore;
using Milvaion.Infrastructure.Persistence;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Helpers;
using Milvasoft.Core.MultiLanguage.EntityBases.Abstract;
using Milvasoft.Core.MultiLanguage.Manager;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Serilog;

namespace Milvaion.Api.Migrations;

/// <summary>
/// Applies migrations when the application starts.
/// </summary>
/// <param name="scopeFactory"></param>
public class MigrationHostedService(IServiceScopeFactory scopeFactory) : IHostedService
{
    readonly IServiceScopeFactory _scopeFactory = scopeFactory;

    /// <summary>
    /// Starts hosted service.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        try
        {
            Log.Logger.Information("Database initialization started..");

            var pendingMigrations = await context.Database.GetPendingMigrationsAsync(cancellationToken);

            if (!pendingMigrations.IsNullOrEmpty())
                await context.Database.MigrateAsync(cancellationToken);

            var migrator = new DatabaseMigrator(scope.ServiceProvider);

            var upgradedWorkflows = await migrator.UpgradeWorkflowDefinitionsAsync(cancellationToken);

            if (upgradedWorkflows > 0)
                Log.Logger.Information("Upgraded {Count} workflows to definition version {Version}", upgradedWorkflows, WorkflowDefinition.CurrentSchemaVersion);

            var rootPassword = Environment.GetEnvironmentVariable("MILVAION_ROOT_PASSWORD");

            var permissionManager = scope.ServiceProvider.GetRequiredService<IPermissionManager>();

            var isTestEnv = Environment.GetEnvironmentVariable("IsTestEnv");

            if (string.IsNullOrWhiteSpace(isTestEnv) || isTestEnv == "false")
            {
                var result = await migrator.InitDatabaseAsync(permissionManager, rootPassword, cancellationToken);

                Console.WriteLine("Database initialization result: " + string.Join('/', result.Messages.Select(i => i.Message)));

                var permissionSync = await migrator.SyncPermissionsOnStartupAsync(permissionManager, cancellationToken);

                Log.Logger.Information("Permission sync: {Result}", permissionSync.Data);

                await scope.ServiceProvider.GetRequiredService<ISetupService>().AnnounceAsync(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            Log.Logger.Error(ex, "An error occurred while database initialization.");
        }

        // After the migrations: on a new database there are no tables to read before them.
        try
        {
            var languages = await context.Languages.ToListAsync(cancellationToken);

            var languageSeed = languages.Cast<ILanguage>().ToList();

            MultiLanguageManager.UpdateLanguagesList(languageSeed);

            var permissionManager = scope.ServiceProvider.GetRequiredService<IPermissionManager>();

            var permissions = await permissionManager.GetAllPermissionsAsync(cancellationToken);

            foreach (var permission in permissions)
                PermissionCatalog.Permissions.Add(permission);

        }
        catch (Exception ex)
        {
            Log.Logger.Error(ex, "An error occurred while initializing language list.");
        }
    }

    /// <summary>
    /// Stops hosted service.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}