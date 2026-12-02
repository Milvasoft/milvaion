using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using StackExchange.Redis;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Identity;

/// <inheritdoc cref="IIdentityProviderRegistry"/>
/// <remarks>
/// A change is announced over Redis pub/sub. The cache also expires on its own, so an instance that missed the message
/// still stops accepting a disabled provider shortly afterwards.
/// </remarks>
public sealed class IdentityProviderRegistry(IServiceScopeFactory scopeFactory,
                                             MilvaionConfig config,
                                             ISecretCipher cipher,
                                             IConnectionMultiplexer redis,
                                             ILogger<IdentityProviderRegistry> logger) : IIdentityProviderRegistry, IHostedService
{
    private const string _invalidationChannel = "milvaion:identity-providers:invalidated";
    private static readonly TimeSpan _maxAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private volatile CachedSnapshot _cached;
    private int _version;

    /// <inheritdoc/>
    public async Task<IdentityProviderSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        var current = _cached;

        if (IsFresh(current))
            return current.Snapshot;

        await _loadLock.WaitAsync(cancellationToken);

        try
        {
            var cached = _cached;

            if (IsFresh(cached))
                return cached.Snapshot;

            // Read before loading: a change announced while the rows are being read makes the result stale again.
            var version = Volatile.Read(ref _version);

            try
            {
                var snapshot = IdentityProviderSnapshot.Build(config?.Authentication, await LoadAsync(cancellationToken));

                _cached = new CachedSnapshot(snapshot, version, DateTime.UtcNow.Add(_maxAge));

                return snapshot;
            }
            catch (Exception ex) when (cached is not null && ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Identity providers could not be reloaded; the last known ones stay in effect.");

                _cached = cached with { Version = version, ExpiresAt = DateTime.UtcNow.Add(_retryDelay) };

                return cached.Snapshot;
            }
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _version);

        try
        {
            await redis.GetSubscriber().PublishAsync(RedisChannel.Literal(_invalidationChannel), "reload");
        }
        catch (Exception ex)
        {
            // The other instances catch up when their cache expires.
            logger.LogWarning(ex, "Failed to announce an identity provider change over Redis.");
        }
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await redis.GetSubscriber().SubscribeAsync(RedisChannel.Literal(_invalidationChannel), (_, _) => Interlocked.Increment(ref _version));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to subscribe to the identity provider channel.");
        }
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private bool IsFresh(CachedSnapshot cached) => cached is not null && cached.Version == Volatile.Read(ref _version) && DateTime.UtcNow < cached.ExpiresAt;

    private async Task<List<ResolvedIdentityProvider>> LoadAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Ids are version 7, so this is creation order.
        var rows = await dbContext.IdentityProviders.AsNoTracking().OrderBy(p => p.Id).ToListAsync(cancellationToken);

        return [.. rows.Select(Resolve)];
    }

    private ResolvedIdentityProvider Resolve(IdentityProvider row)
    {
        OidcOptions oidc = null;
        LdapOptions ldap = null;

        try
        {
            if (row.Type == ExternalProvider.Oidc)
            {
                oidc = IdentityProviderSettings.Decrypt<OidcOptions>(cipher, row);
                oidc.Enabled = row.Enabled;
                oidc.RoleMappings = RoleMappingResolver.ToDictionary(row.RoleMappings);
            }
            else if (row.Type == ExternalProvider.Ldap)
            {
                ldap = IdentityProviderSettings.Decrypt<LdapOptions>(cipher, row);
                ldap.Enabled = row.Enabled;
                ldap.RoleMappings = RoleMappingResolver.ToDictionary(row.RoleMappings);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException)
        {
            // JSON errors can quote the document, which holds secrets.
            logger.LogWarning("The settings of identity provider {Name} could not be read, so it cannot be used: {Reason}", row.Name, ex is JsonException ? "invalid format" : ex.Message);

            oidc = null;
            ldap = null;
        }

        return new ResolvedIdentityProvider
        {
            Id = row.Id,
            Type = row.Type,
            Name = row.Name,
            Enabled = row.Enabled,
            Oidc = oidc,
            Ldap = ldap,
            RoleMappings = row.RoleMappings ?? [],
            SettingsUnreadable = oidc is null && ldap is null
        };
    }

    private sealed record CachedSnapshot(IdentityProviderSnapshot Snapshot, int Version, DateTime ExpiresAt);
}
