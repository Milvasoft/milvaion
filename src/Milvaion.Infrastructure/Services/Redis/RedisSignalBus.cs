using Milvaion.Application.Interfaces.Coordination;
using StackExchange.Redis;

namespace Milvaion.Infrastructure.Services.Redis;

/// <summary>
/// Redis pub/sub <see cref="ISignalBus"/>. Channel names are used as given, without the key prefix.
/// </summary>
public class RedisSignalBus(IConnectionMultiplexer redis) : ISignalBus
{
    /// <inheritdoc/>
    public Task PublishAsync(string channel, string payload, CancellationToken cancellationToken = default)
        => redis.GetSubscriber().PublishAsync(RedisChannel.Literal(channel), payload);

    /// <inheritdoc/>
    public async Task<IAsyncDisposable> SubscribeAsync(string channel, Action<string> handler, CancellationToken cancellationToken = default)
    {
        var redisChannel = RedisChannel.Literal(channel);

        void OnMessage(RedisChannel _, RedisValue value) => handler(value.ToString());

        await redis.GetSubscriber().SubscribeAsync(redisChannel, OnMessage);

        return new Subscription(redis, redisChannel, OnMessage);
    }

    private sealed class Subscription(IConnectionMultiplexer redis, RedisChannel channel, Action<RedisChannel, RedisValue> handler) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await redis.GetSubscriber().UnsubscribeAsync(channel, handler);
    }
}
