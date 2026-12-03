using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Identity.Abstract;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Infrastructure.Services.Setup;

/// <inheritdoc cref="ISetupService"/>
public class SetupService(MilvaionDbContext dbContext, IMilvaUserManager<User, int> userManager, ILogger<SetupService> logger) : ISetupService
{
    private const int _tokenBytes = 16;

    /// <inheritdoc/>
    public async Task<bool> IsRequiredAsync(CancellationToken cancellationToken = default)
    {
        if (await HasAdministratorAsync(cancellationToken))
            return false;

        return await dbContext.Database.SqlQuery<int>($"""SELECT 1 AS "Value" FROM "SetupToken" """).AnyAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task AnnounceAsync(CancellationToken cancellationToken = default)
    {
        var token = await IssueTokenAsync(cancellationToken);

        // Not through the logger: its sinks may keep it for longer than it is meant to be known.
        if (token != null)
            Console.WriteLine($"Milvaion setup token: {token}{Environment.NewLine}Open the dashboard and enter it to set the password of '{GlobalConstant.RootUsername}'. A restart prints a new one.");
    }

    /// <inheritdoc/>
    public async Task<string> IssueTokenAsync(CancellationToken cancellationToken = default)
    {
        if (await HasAdministratorAsync(cancellationToken))
        {
            await dbContext.Database.ExecuteSqlAsync($"""DELETE FROM "SetupToken" """, cancellationToken);

            return null;
        }

        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(_tokenBytes));

        await dbContext.Database.ExecuteSqlAsync($"""
            INSERT INTO "SetupToken" ("Id", "TokenHash") VALUES (1, {Hash(token)})
            ON CONFLICT ("Id") DO UPDATE SET "TokenHash" = EXCLUDED."TokenHash", "CreatedAt" = clock_timestamp()
            """, cancellationToken);

        return token;
    }

    /// <inheritdoc/>
    public async Task<bool> CompleteAsync(string token, string password, CancellationToken cancellationToken = default)
    {
        var hash = Hash(token);

        var completed = await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            // The row lock of the delete decides a race: the second caller waits here and then finds nothing.
            if (await dbContext.Database.ExecuteSqlAsync($"""DELETE FROM "SetupToken" WHERE "TokenHash" = {hash}""", cancellationToken) == 0)
                return false;

            if (await HasAdministratorAsync(cancellationToken))
            {
                await transaction.CommitAsync(cancellationToken);

                return false;
            }

            var root = new User { UserName = GlobalConstant.RootUsername };

            userManager.SetPasswordHash(root, password);

            var updated = await dbContext.Users.Where(u => u.UserName == GlobalConstant.RootUsername && u.PasswordHash == null)
                                         .ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, root.PasswordHash)
                                                                   .SetProperty(u => u.SecurityStamp, Guid.NewGuid().ToString("N")), cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            return updated == 1;
        });

        if (completed)
            logger.LogInformation("First-run setup finished: the administrator {UserName} can sign in.", GlobalConstant.RootUsername);
        else
            logger.LogWarning("First-run setup was refused: wrong or used token.");

        return completed;
    }

    /// <summary>
    /// The seeded root user counts once it has a password, anyone else with every permission at once. A deleted administrator
    /// counts too: deleting one must not open the setup again.
    /// </summary>
    private Task<bool> HasAdministratorAsync(CancellationToken cancellationToken)
        => dbContext.Users.IgnoreQueryFilters()
                          .AnyAsync(u => u.UserName == GlobalConstant.RootUsername
                                              ? u.PasswordHash != null
                                              : u.RoleRelations.Any(r => r.Role.RolePermissionRelations.Any(p => p.Permission.Name == nameof(PermissionCatalog.App.SuperAdmin)
                                                                                                           && p.Permission.PermissionGroup == nameof(PermissionCatalog.App))), cancellationToken);

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
