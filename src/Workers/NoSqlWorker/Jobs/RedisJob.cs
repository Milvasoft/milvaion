using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using NoSqlWorker.Services;
using StackExchange.Redis;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Runs a Redis operation: Get, Set, Delete, DeleteByPattern, ListPush, ListPop, ListRange, Publish or Keys.
/// </summary>
public class RedisJob(RedisConnectionProvider provider) : IAsyncJobWithResult<RedisJobData, RedisJobResult>
{
    private const int _deleteBatchSize = 100;

    /// <inheritdoc/>
    public async Task<RedisJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RedisJobData>() ?? throw new PermanentJobException("RedisJobData is required but was null");

        var config = provider.GetConfig(data.Connection);

        RedisRules.EnsureAllowed(data, config, data.Connection);

        var multiplexer = await provider.GetAsync(data.Connection, data.Credentials);
        var databaseNumber = data.Database >= 0 ? data.Database : config.Database;
        var db = multiplexer.GetDatabase(databaseNumber);
        var prefix = config.KeyPrefix ?? string.Empty;
        var maxKeys = NoSqlRules.Effective(data.MaxKeys, provider.Options.MaxAffectedItems);
        var maxItems = provider.Options.MaxResultItems;

        context.LogInformation($"Redis {data.Operation} on '{data.Connection}' db {databaseNumber}");

        var result = new RedisJobResult { Operation = data.Operation.ToString(), Connection = data.Connection, Database = databaseNumber };

        try
        {
            switch (data.Operation)
            {
                case RedisOperation.Get:
                    if (data.Keys is { Count: > 0 })
                    {
                        var keys = AllKeys(data).ToList();

                        if (keys.Count > maxItems && maxItems > 0)
                            throw new PermanentJobException($"Get with {keys.Count} keys is over the limit of {maxItems}.");

                        // One GET per key rather than MGET, so keys in different cluster slots work
                        var values = await Task.WhenAll(keys.Select(k => db.StringGetAsync(RedisRules.ApplyPrefix(prefix, k))));

                        result.Values = [];

                        for (var i = 0; i < keys.Count; i++)
                            result.Values[keys[i]] = values[i].IsNull ? null : values[i].ToString();

                        result.Count = values.Count(v => !v.IsNull);
                    }
                    else
                    {
                        var value = await db.StringGetAsync(RedisRules.ApplyPrefix(prefix, data.Key));

                        result.Value = value.IsNull ? null : value.ToString();
                        result.Count = value.IsNull ? 0 : 1;
                    }
                    break;

                case RedisOperation.Set:
                    {
                        var when = data.Condition switch
                        {
                            RedisSetCondition.IfNotExists => When.NotExists,
                            RedisSetCondition.IfExists => When.Exists,
                            _ => When.Always
                        };

                        TimeSpan? ttl = data.TtlSeconds > 0 ? TimeSpan.FromSeconds(data.TtlSeconds) : null;

                        result.Written = await db.StringSetAsync(RedisRules.ApplyPrefix(prefix, data.Key), data.Value, ttl, when);
                        result.Count = result.Written ? 1 : 0;
                        break;
                    }

                case RedisOperation.Delete:
                    {
                        var keys = AllKeys(data).ToList();

                        if (keys.Count > maxKeys)
                            throw new PermanentJobException($"Delete with {keys.Count} keys is over the limit of {maxKeys}.");

                        result.Count = await DeleteKeysAsync(db, [.. keys.Select(k => (RedisKey)RedisRules.ApplyPrefix(prefix, k))]);
                        break;
                    }

                case RedisOperation.DeleteByPattern:
                    {
                        var (keys, truncated) = await ScanAsync(multiplexer, databaseNumber, RedisRules.ApplyPrefixToPattern(prefix, data.Pattern), maxKeys, context.CancellationToken);

                        if (truncated)
                            throw new PermanentJobException($"Pattern '{data.Pattern}' matches more than {maxKeys} key(s); nothing was deleted. Narrow the pattern or raise MaxKeys (capped by the worker's MaxAffectedItems).");

                        result.Count = await DeleteKeysAsync(db, [.. keys]);
                        result.Items = [.. keys.Select(k => RedisRules.StripPrefix(prefix, k))];
                        break;
                    }

                case RedisOperation.Keys:
                    {
                        var limit = NoSqlRules.Effective(data.MaxKeys, maxItems);
                        var (keys, truncated) = await ScanAsync(multiplexer, databaseNumber, RedisRules.ApplyPrefixToPattern(prefix, data.Pattern), limit, context.CancellationToken);

                        result.Items = [.. keys.Select(k => RedisRules.StripPrefix(prefix, k))];
                        result.Count = result.Items.Count;
                        result.Truncated = truncated;
                        break;
                    }

                case RedisOperation.ListPush:
                    {
                        var key = RedisRules.ApplyPrefix(prefix, data.Key);
                        var values = (data.Values is { Count: > 0 } ? data.Values : [data.Value]).Select(v => (RedisValue)v).ToArray();

                        result.Count = data.Side == RedisListSide.Left ? await db.ListLeftPushAsync(key, values) : await db.ListRightPushAsync(key, values);

                        if (data.TtlSeconds > 0)
                            await db.KeyExpireAsync(key, TimeSpan.FromSeconds(data.TtlSeconds));
                        break;
                    }

                case RedisOperation.ListPop:
                    {
                        var key = RedisRules.ApplyPrefix(prefix, data.Key);
                        var count = NoSqlRules.Effective(data.Count, maxItems);

                        if (count == 1)
                        {
                            var value = data.Side == RedisListSide.Left ? await db.ListLeftPopAsync(key) : await db.ListRightPopAsync(key);

                            result.Value = value.IsNull ? null : value.ToString();
                            result.Items = value.IsNull ? [] : [value.ToString()];
                        }
                        else
                        {
                            var values = data.Side == RedisListSide.Left ? await db.ListLeftPopAsync(key, count) : await db.ListRightPopAsync(key, count);

                            result.Items = [.. (values ?? []).Select(v => v.ToString())];
                            result.Value = result.Items.FirstOrDefault();
                        }

                        result.Count = result.Items.Count;
                        break;
                    }

                case RedisOperation.ListRange:
                    {
                        var values = await db.ListRangeAsync(RedisRules.ApplyPrefix(prefix, data.Key), data.Start, data.Stop);

                        result.Truncated = maxItems > 0 && values.Length > maxItems;
                        result.Items = [.. values.Take(maxItems > 0 ? maxItems : values.Length).Select(v => v.ToString())];
                        result.Count = result.Items.Count;
                        break;
                    }

                case RedisOperation.Publish:
                    result.Count = await multiplexer.GetSubscriber().PublishAsync(RedisChannel.Literal(data.Channel), data.Message);
                    break;

                default:
                    throw new PermanentJobException($"Unknown Redis operation: {data.Operation}");
            }
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("WRONGTYPE", StringComparison.Ordinal) || ex.Message.StartsWith("NOPERM", StringComparison.Ordinal) || ex.Message.StartsWith("ERR", StringComparison.Ordinal))
        {
            context.LogError($"Redis {data.Operation} failed: {ex.Message}");
            throw new PermanentJobException($"Redis error: {ex.Message}", ex);
        }

        context.LogInformation($"Redis {data.Operation} done: count {result.Count}{(result.Truncated ? " (truncated)" : "")}");

        return result;
    }

    private static IEnumerable<string> AllKeys(RedisJobData data)
    {
        if (!string.IsNullOrEmpty(data.Key))
            yield return data.Key;

        foreach (var key in data.Keys ?? [])
            if (!string.IsNullOrEmpty(key))
                yield return key;
    }

    /// <summary>
    /// Deletes keys one by one in pipelined batches, so keys in different cluster slots work.
    /// </summary>
    private static async Task<long> DeleteKeysAsync(IDatabase db, IReadOnlyList<RedisKey> keys)
    {
        long deleted = 0;

        foreach (var batch in keys.Chunk(_deleteBatchSize))
            deleted += (await Task.WhenAll(batch.Select(k => db.KeyDeleteAsync(k)))).Count(d => d);

        return deleted;
    }

    /// <summary>
    /// SCANs every primary for keys matching the pattern, collecting at most <paramref name="limit"/>. Truncated is true when at
    /// least one more key matched.
    /// </summary>
    private static async Task<(List<string> Keys, bool Truncated)> ScanAsync(ConnectionMultiplexer multiplexer, int database, string pattern, int limit, CancellationToken cancellationToken)
    {
        var keys = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var endpoint in multiplexer.GetEndPoints())
        {
            var server = multiplexer.GetServer(endpoint);

            if (!server.IsConnected || server.IsReplica)
                continue;

            await foreach (var key in server.KeysAsync(database, pattern, pageSize: 250).WithCancellation(cancellationToken))
            {
                var text = key.ToString();

                if (!seen.Add(text))
                    continue;

                if (keys.Count >= limit)
                    return (keys, true);

                keys.Add(text);
            }
        }

        return (keys, false);
    }
}
