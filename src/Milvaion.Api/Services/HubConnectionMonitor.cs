using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Persistence.Context;
using System.Collections.Concurrent;
using System.Globalization;

namespace Milvaion.Api.Services;

/// <summary>
/// Closes the hub connections of external users who may no longer be here: their provider was disabled or removed, or
/// they were locked. A connection is authenticated only when it opens, so nothing else would end it. Every instance
/// checks its own connections.
/// </summary>
public sealed class HubConnectionMonitor(IServiceScopeFactory scopeFactory, IIdentityProviderRegistry registry, ILogger<HubConnectionMonitor> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(5);

    private readonly ConcurrentDictionary<string, (HubCallerContext Context, int UserId)> _connections = new();

    /// <summary>
    /// Starts watching a connection. False when its user may not connect.
    /// </summary>
    public async Task<bool> TryAddAsync(HubCallerContext context)
    {
        // Api keys have no user.
        if (!int.TryParse(context.User?.FindFirst(MilvaionClaimTypes.UserId)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId))
            return true;

        // Watched before the check, so a change in between is not missed.
        _connections[context.ConnectionId] = (context, userId);

        try
        {
            if ((await GetRefusedUsersAsync([userId], context.ConnectionAborted)).Count == 0)
                return true;
        }
        catch
        {
            Remove(context.ConnectionId);
            throw;
        }

        Remove(context.ConnectionId);

        return false;
    }

    /// <summary>
    /// Stops watching a connection.
    /// </summary>
    public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await CloseRefusedAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogError(ex, "The hub connections of external users could not be checked.");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task CloseRefusedAsync(CancellationToken cancellationToken)
    {
        var connections = _connections.Values.ToList();

        if (connections.Count == 0)
            return;

        var refused = await GetRefusedUsersAsync([.. connections.Select(c => c.UserId).Distinct()], cancellationToken);

        foreach (var connection in connections.Where(c => refused.Contains(c.UserId)))
            connection.Context.Abort();
    }

    private async Task<HashSet<int>> GetRefusedUsersAsync(int[] userIds, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var users = await dbContext.Users.AsNoTracking()
                                         .Where(u => userIds.Contains(u.Id) && u.Provider != ExternalProvider.Local)
                                         .Select(u => new { u.Id, u.Provider, u.Issuer, u.LockoutEnd })
                                         .ToListAsync(cancellationToken);

        if (users.Count == 0)
            return [];

        var providers = await registry.GetAsync(cancellationToken);
        var now = DateTimeOffset.UtcNow;

        return [.. users.Where(u => u.LockoutEnd > now || !IsProviderUsable(providers, u.Provider, u.Issuer)).Select(u => u.Id)];
    }

    private static bool IsProviderUsable(IdentityProviderSnapshot providers, ExternalProvider provider, string issuer) => provider == ExternalProvider.Ldap
        ? string.Equals(providers.UsableLdap?.Ldap.Host, issuer, StringComparison.OrdinalIgnoreCase)
        : providers.FindOidcByIssuer(issuer) is not null;
}
