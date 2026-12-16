using Microsoft.Extensions.Options;
using Milvaion.Application.Execution;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Redis;
using StackExchange.Redis;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Rate limit counters in Redis: one key per counter and window, which expires with its window. A Lua script checks every
/// counter of a run and spends from all of them only when all have room, so a run never spends half of its units.
/// </summary>
/// <remarks>
/// The keys of a project share a hash tag, so the script works on a Redis cluster as long as one run uses limits of its
/// own project, which is always the case.
/// </remarks>
public sealed class RedisRateLimitCounters(IConnectionMultiplexer redis, IOptions<RedisOptions> options) : IRateLimitCounters
{
    private const string TakeScript = """
        local n = #KEYS
        for i = 1, n do
          local used = tonumber(redis.call('GET', KEYS[i]) or '0')
          if used + tonumber(ARGV[i * 3 - 2]) > tonumber(ARGV[i * 3 - 1]) then return {i, used} end
        end
        for i = 1, n do
          redis.call('INCRBY', KEYS[i], ARGV[i * 3 - 2])
          redis.call('PEXPIRE', KEYS[i], ARGV[i * 3])
        end
        return {0, 0}
        """;

    /// <inheritdoc/>
    public async Task<RateLimitTakeResult> TryTakeAsync(IReadOnlyList<RateLimitTake> takes, DateTime now, CancellationToken cancellationToken)
    {
        if (takes.Count == 0)
            return RateLimitTakeResult.Ok;

        var keys = new RedisKey[takes.Count];
        var args = new RedisValue[takes.Count * 3];

        for (var i = 0; i < takes.Count; i++)
        {
            var take = takes[i];
            var end = RateLimitRules.WindowEnd(take.Window, now);

            keys[i] = Key(take.ProjectId, take.Name, take.Window, now, take.Key);
            args[i * 3] = take.Units;
            args[i * 3 + 1] = take.Limit;

            // A second more than the window, so a clock a little behind the server's does not find an expired counter.
            args[i * 3 + 2] = (long)(end - now).TotalMilliseconds + 1000;
        }

        var result = (RedisResult[])await Database().ScriptEvaluateAsync(TakeScript, keys, args);
        var full = (int)result[0];

        if (full == 0)
            return RateLimitTakeResult.Ok;

        var take0 = takes[full - 1];

        return new RateLimitTakeResult(false, take0, (int)result[1], RateLimitRules.WindowEnd(take0.Window, now));
    }

    /// <inheritdoc/>
    public async Task<List<RateLimitUsage>> GetUsageAsync(int projectId, IReadOnlyList<(string Name, RateLimitWindow Window, bool PerKey)> limits, DateTime now, int topKeys, CancellationToken cancellationToken)
    {
        var db = Database();
        var usage = new List<RateLimitUsage>();

        foreach (var (name, window, perKey) in limits)
        {
            var end = RateLimitRules.WindowEnd(window, now);

            if (!perKey)
            {
                var value = await db.StringGetAsync(Key(projectId, name, window, now, null));
                usage.Add(new RateLimitUsage(name, value.HasValue ? (int)value : 0, null, end));
                continue;
            }

            // The keys of a per-key limit: scanned on the server that holds the hash tag of the project.
            var prefix = Key(projectId, name, window, now, "");
            var server = redis.GetServer(redis.GetEndPoints().First(e => redis.GetServer(e).IsConnected && !redis.GetServer(e).IsReplica));
            var found = new List<RedisKey>();

            await foreach (var key in server.KeysAsync(db.Database, pattern: Escape(prefix) + "*", pageSize: 500))
            {
                found.Add(key);

                if (found.Count >= 5000)
                    break;
            }

            var values = found.Count == 0 ? [] : await db.StringGetAsync([.. found]);
            var keys = found.Select((k, i) => new RateLimitKeyUsage(((string)k)[prefix.Length..], values[i].HasValue ? (int)values[i] : 0)).ToList();

            usage.Add(new RateLimitUsage(name, keys.Sum(k => k.Used), [.. keys.OrderByDescending(k => k.Used).ThenBy(k => k.Key, StringComparer.Ordinal).Take(topKeys)], end));
        }

        return usage;
    }

    // milvaion:rl:{7}:erp-api:Minute:1765929600:customer-42. The window start keeps windows apart; the braces keep the keys of
    // a project on one cluster slot, so the script may touch several of them.
    private string Key(int projectId, string name, RateLimitWindow window, DateTime now, string key)
    {
        var start = new DateTimeOffset(RateLimitRules.WindowStart(window, now)).ToUnixTimeSeconds();
        var head = $"{options.Value.KeyPrefix}rl:{{{projectId}}}:{name}:{window}:{start}";

        return key == null ? head : $"{head}:{RateLimitRules.KeyValue(key)}";
    }

    private static string Escape(string pattern) => pattern.Replace("\\", "\\\\").Replace("*", "\\*").Replace("?", "\\?").Replace("[", "\\[").Replace("]", "\\]");

    private IDatabase Database() => redis.IsConnected
        ? redis.GetDatabase()
        : throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis is not connected.");
}
