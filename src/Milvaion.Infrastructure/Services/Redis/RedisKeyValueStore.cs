using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Coordination;
using StackExchange.Redis;

namespace Milvaion.Infrastructure.Services.Redis;

/// <summary>
/// Redis <see cref="IKeyValueStore"/>. Every key gets the configured prefix.
/// </summary>
public class RedisKeyValueStore(IConnectionMultiplexer redis, IOptions<RedisOptions> options) : IKeyValueStore
{
    /// <inheritdoc/>
    public async Task<string> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var value = await Database().StringGetAsync(Key(key));

        return value.HasValue ? value.ToString() : null;
    }

    /// <inheritdoc/>
    public Task SetAsync(string key, string value, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
        => ttl is { } expiry ? Database().StringSetAsync(Key(key), value, expiry) : Database().StringSetAsync(Key(key), value);

    /// <inheritdoc/>
    public Task<bool> TrySetAsync(string key, string value, TimeSpan ttl, CancellationToken cancellationToken = default)
        => Database().StringSetAsync(Key(key), value, ttl, When.NotExists);

    /// <inheritdoc/>
    public Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default) => Database().KeyDeleteAsync(Key(key));

    /// <inheritdoc/>
    public Task<bool> DeleteIfEqualsAsync(string key, string expectedValue, CancellationToken cancellationToken = default)
        => Database().LockReleaseAsync(Key(key), expectedValue);

    private RedisKey Key(string key) => $"{options.Value.KeyPrefix}{key}";

    // Fails at once while disconnected instead of making every caller wait for the command timeout.
    private IDatabase Database() => redis.IsConnected
        ? redis.GetDatabase()
        : throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis is not connected.");
}
