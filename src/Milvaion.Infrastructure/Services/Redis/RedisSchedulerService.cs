using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Services.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Utils;
using StackExchange.Redis;
using Milvaion.Application.Utils.Scheduling;

namespace Milvaion.Infrastructure.Services.Redis;

/// <summary>
/// Redis-based job scheduler implementation using ZSET.
/// </summary>
public class RedisSchedulerService : ISchedulerStore
{
    private readonly RedisConnectionService _redisConnection;
    private readonly RedisOptions _options;
    private readonly IMilvaLogger _logger;
    private readonly IDatabase _database;
    private readonly IRedisCircuitBreaker _circuitBreaker;

    /// <summary>
    /// Gets the Redis key for running jobs SET.
    /// </summary>
    private string RunningJobsKey => $"{_options.KeyPrefix}running_jobs";

    /// <summary>
    /// Initializes a new instance of the <see cref="RedisSchedulerService"/> class.
    /// </summary>
    public RedisSchedulerService(RedisConnectionService redisConnection,
                                 IOptions<RedisOptions> options,
                                 IRedisCircuitBreaker circuitBreaker,
                                 ILoggerFactory loggerFactory)
    {
        _redisConnection = redisConnection;
        _options = options.Value;
        _circuitBreaker = circuitBreaker;
        _logger = loggerFactory.CreateMilvaLogger<RedisSchedulerService>();
        _database = _redisConnection.Database;
    }

    /// <inheritdoc/>
    public Task<long> RemoveAllRunningJobsForWorkerAsync(string workerId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    if (string.IsNullOrWhiteSpace(workerId))
                        return 0L;

                    // Strategy: We store cached job details keyed by job:{jobId}. Each cached job contains WorkerId.
                    // Scan known cached keys (approx) is expensive. Instead, we maintain a separate Redis set which maps workerId -> running jobIds.
                    // If such set does not exist, fallback to scanning running_jobs and try to inspect cached job details.

                    var workerRunningKey = $"{_options.KeyPrefix}running_jobs_by_worker:{workerId}";

                    // If worker-specific set exists, remove those members from global running set and return count
                    if (await _database.KeyExistsAsync(workerRunningKey))
                    {
                        var members = new List<RedisValue>();

                        // Use SSCAN to avoid loading all members into memory at once
                        await foreach (var member in _database.SetScanAsync(workerRunningKey, pageSize: 100))
                        {
                            members.Add(member);
                        }

                        if (members.IsNullOrEmpty())
                        {
                            await _database.KeyDeleteAsync(workerRunningKey);
                            return 0L;
                        }

                        // Remove each from global running set using pipeline
                        var redisValues = members.Select(m => (RedisValue)m.ToString()).ToArray();
                        var removed = await _database.SetRemoveAsync(RunningJobsKey, redisValues);

                        // Delete worker-specific set
                        await _database.KeyDeleteAsync(workerRunningKey);

                        _logger.Debug("Removed {Count} running jobs for worker {WorkerId} from Redis running set", removed, workerId);
                        return removed;
                    }

                    // Fallback: iterate running_jobs set using SSCAN and check cached job details for workerId match
                    var toRemove = new List<RedisValue>();

                    await foreach (var member in _database.SetScanAsync(RunningJobsKey, pageSize: 100))
                    {
                        if (!Guid.TryParse(member.ToString(), out var jobId))
                            continue;

                        // Cached job key pattern: job:{jobId}
                        var cachedKey = $"{_options.KeyPrefix}job:{jobId}";

                        if (!await _database.KeyExistsAsync(cachedKey))
                            continue;

                        var workerField = await _database.HashGetAsync(cachedKey, "WorkerId");

                        if (!workerField.IsNullOrEmpty && workerField.ToString() == workerId)
                        {
                            toRemove.Add(member);
                        }
                    }

                    if (!toRemove.IsNullOrEmpty())
                    {
                        var removed = await _database.SetRemoveAsync(RunningJobsKey, [.. toRemove]);
                        _logger.Debug("Fallback removed {Count} running jobs for worker {WorkerId}", removed, workerId);
                        return removed;
                    }

                    return 0L;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to clean running jobs for worker {WorkerId}", workerId);
                    return 0L;
                }
            },
            fallback: async () => 0L,
            operationName: "RemoveAllRunningJobsForWorkerAsync",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> AddToScheduledSetAsync(Guid jobId, DateTime executeAt, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var score = GetUnixTimestamp(executeAt);

                    var added = await _database.SortedSetAddAsync(_options.ScheduledJobsKey, jobId.ToString(), score);

                    if (added)
                        _logger.Debug("Job {JobId} added to Redis ZSET with score {Score} (ExecuteAt: {ExecuteAt})", jobId, score, executeAt);

                    return added;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to add job {JobId} to Redis ZSET", jobId);
                    throw;
                }
            },
            fallback: async () => false,
            operationName: "AddToScheduledSet",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<List<Guid>> GetDueJobsAsync(DateTime now, int limit = 100, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var maxScore = GetUnixTimestamp(now);

                    // ZRANGEBYSCORE scheduled_jobs -inf {NOW} LIMIT 0 100
                    var values = await _database.SortedSetRangeByScoreAsync(_options.ScheduledJobsKey,
                                                                            start: double.NegativeInfinity,
                                                                            stop: maxScore,
                                                                            take: limit,
                                                                            order: Order.Ascending);

                    var jobIds = values.Where(v => v.HasValue && Guid.TryParse(v.ToString(), out _))
                                       .Select(v => Guid.Parse(v.ToString()))
                                       .ToList();

                    _logger.Debug("Retrieved {Count} due jobs from Redis (maxScore: {MaxScore}, now: {Now})", jobIds.Count, maxScore, now);

                    return jobIds;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get due jobs from Redis");
                    throw;
                }
            },
            fallback: async () => [],
            operationName: "GetDueJobs",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<List<KeyValuePair<Guid, DateTime>>> GetScheduledJobsInRangeAsync(DateTime from, DateTime? to = null, int limit = 100, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var minScore = GetUnixTimestamp(from);
                    var maxScore = to.HasValue ? GetUnixTimestamp(to.Value) : double.PositiveInfinity;

                    // ZRANGEBYSCORE scheduled_jobs {FROM} {TO} WITHSCORES LIMIT 0 {LIMIT}
                    var entries = await _database.SortedSetRangeByScoreWithScoresAsync(_options.ScheduledJobsKey,
                                                                                       start: minScore,
                                                                                       stop: maxScore,
                                                                                       take: limit,
                                                                                       order: Order.Ascending);

                    var result = new List<KeyValuePair<Guid, DateTime>>(entries.Length);

                    foreach (var entry in entries)
                    {
                        if (!entry.Element.HasValue || !Guid.TryParse(entry.Element.ToString(), out var jobId))
                            continue;

                        var scheduledAt = DateTimeOffset.FromUnixTimeSeconds((long)entry.Score).UtcDateTime;

                        result.Add(new KeyValuePair<Guid, DateTime>(jobId, scheduledAt));
                    }

                    _logger.Debug("Retrieved {Count} scheduled jobs from Redis in range {From} - {To}", result.Count, from, to);

                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get scheduled jobs in range from Redis");
                    throw;
                }
            },
            fallback: async () => [],
            operationName: "GetScheduledJobsInRange",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> RemoveFromScheduledSetAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var removed = await _database.SortedSetRemoveAsync(_options.ScheduledJobsKey, jobId.ToString());

                    if (removed)
                        _logger.Debug("Job {JobId} removed from Redis ZSET", jobId);

                    return removed;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to remove job {JobId} from Redis", jobId);
                    throw;
                }
            },
            fallback: async () => false,
            operationName: "RemoveFromScheduledSet",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<long> RemoveFromScheduledSetBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var jobIdsList = jobIds.ToList();

                if (jobIdsList.IsNullOrEmpty())
                    return 0L;

                try
                {
                    // Convert GUIDs to RedisValue array
                    var redisValues = jobIdsList.Select(id => (RedisValue)id.ToString()).ToArray();

                    var removed = await _database.SortedSetRemoveAsync(_options.ScheduledJobsKey, redisValues);

                    _logger.Debug("Removed {Count}/{Total} jobs from Redis ZSET (bulk)", removed, jobIdsList.Count);

                    return removed;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to bulk remove {Count} jobs from Redis ZSET", jobIdsList.Count);
                    throw;
                }
            },
            fallback: async () => 0L,
            operationName: "RemoveFromScheduledSetBulk",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> UpdateScheduleAsync(Guid jobId, DateTime newExecuteAt, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var newScore = GetUnixTimestamp(newExecuteAt);

                    // ZADD updates the score if member exists
                    var updated = await _database.SortedSetAddAsync(_options.ScheduledJobsKey, jobId.ToString(), newScore);

                    _logger.Debug("Job {JobId} schedule updated to {NewExecuteAt} (score: {NewScore})", jobId, newExecuteAt, newScore);

                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to update schedule for job {JobId}", jobId);
                    throw;
                }
            },
            fallback: async () => false,
            operationName: "UpdateSchedule",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<DateTime?> GetScheduledTimeAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync<DateTime?>(
            operation: async () =>
            {
                try
                {
                    var score = await _database.SortedSetScoreAsync(_options.ScheduledJobsKey, jobId.ToString());

                    if (!score.HasValue)
                        return null;

                    return DateTimeOffset.FromUnixTimeSeconds((long)score.Value).UtcDateTime;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get scheduled time for job {JobId}", jobId);
                    throw;
                }
            },
            fallback: async () => null,
            operationName: "GetScheduledTime",
            cancellationToken: cancellationToken
        );

    /// <summary>
    /// Gets scheduled times (ExecuteAt) for multiple jobs in bulk using Redis pipeline.
    /// </summary>
    /// <param name="jobIds">Job IDs to retrieve ExecuteAt values for.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Dictionary mapping JobId to ExecuteAt timestamp (null if not found in ZSET).</returns>
    public Task<Dictionary<Guid, DateTime?>> GetScheduledTimesBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var result = new Dictionary<Guid, DateTime?>();
                var jobIdsList = jobIds.ToList();

                if (jobIdsList.IsNullOrEmpty())
                    return result;

                try
                {
                    // PIPELINE: Fire all SortedSetScore commands at once
                    var tasks = new List<(Guid JobId, Task<double?> Task)>();

                    foreach (var jobId in jobIdsList)
                    {
                        tasks.Add((jobId, _database.SortedSetScoreAsync(_options.ScheduledJobsKey, jobId.ToString())));
                    }

                    // Wait for all pipeline commands to complete
                    await Task.WhenAll(tasks.Select(t => t.Task));

                    // Convert scores to DateTime
                    foreach (var (jobId, task) in tasks)
                    {
                        var score = await task;

                        result[jobId] = score.HasValue
                            ? DateTimeOffset.FromUnixTimeSeconds((long)score.Value).UtcDateTime
                            : null;
                    }

                    _logger.Debug("Pipeline retrieved ExecuteAt for {Count} jobs from ZSET", jobIdsList.Count);

                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get scheduled times in bulk");
                    throw;
                }
            },
            fallback: async () => [],
            operationName: "GetScheduledTimesBulk",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<long> GetScheduledJobsCountAsync(CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    return await _database.SortedSetLengthAsync(_options.ScheduledJobsKey);
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get scheduled jobs count");
                    throw;
                }
            },
            fallback: async () => 0L,
            operationName: "GetScheduledJobsCount",
            cancellationToken: cancellationToken
        );

    /// <summary>
    /// Reads the previous poll time, writes the current one and, on a gap, records the outage - atomically, so two
    /// instances polling at once cannot both see the old value and record overlapping outages.
    /// </summary>
    private const string _recordPollScript = """
        local prev = redis.call('GET', KEYS[1])
        redis.call('SET', KEYS[1], ARGV[1])
        if prev and (tonumber(ARGV[1]) - tonumber(prev)) > tonumber(ARGV[2]) then
            redis.call('SET', KEYS[2], prev .. '|' .. ARGV[1])
        end
        return redis.call('GET', KEYS[2])
        """;

    /// <inheritdoc/>
    public Task<DispatcherOutage> RecordDispatcherPollAsync(DateTime nowUtc, TimeSpan gapThreshold, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var nowMs = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

                var result = await _database.ScriptEvaluateAsync(_recordPollScript,
                                                                 [$"{_options.KeyPrefix}dispatcher:last_poll", $"{_options.KeyPrefix}dispatcher:last_outage"],
                                                                 [nowMs, (long)gapThreshold.TotalMilliseconds]);

                if (result.IsNull)
                    return null;

                var parts = result.ToString().Split('|');

                if (parts.Length != 2 || !long.TryParse(parts[0], out var startMs) || !long.TryParse(parts[1], out var endMs))
                    return null;

                return new DispatcherOutage(DateTimeOffset.FromUnixTimeMilliseconds(startMs).UtcDateTime,
                                            DateTimeOffset.FromUnixTimeMilliseconds(endMs).UtcDateTime);
            },
            fallback: async () => null,
            operationName: "RecordDispatcherPoll",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> TryMarkScheduleLoadedAsync(CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: () => _database.StringSetAsync($"{_options.KeyPrefix}dispatcher:schedule_loaded", DateTime.UtcNow.ToString("O"), when: When.NotExists),
            fallback: async () => false,
            operationName: "TryMarkScheduleLoaded",
            cancellationToken: cancellationToken
        );

    /// <summary>
    /// Writes the outage and the last poll only when no poll was ever recorded.
    /// </summary>
    private const string _seedOutageScript = """
        if redis.call('EXISTS', KEYS[1]) == 1 then
            return 0
        end
        redis.call('SET', KEYS[1], ARGV[2])
        redis.call('SET', KEYS[2], ARGV[1] .. '|' .. ARGV[2])
        return 1
        """;

    /// <inheritdoc/>
    public Task<bool> SeedDispatcherOutageAsync(DispatcherOutage outage, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var startMs = new DateTimeOffset(DateTime.SpecifyKind(outage.StartUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
                var endMs = new DateTimeOffset(DateTime.SpecifyKind(outage.EndUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

                var result = await _database.ScriptEvaluateAsync(_seedOutageScript,
                                                                 [$"{_options.KeyPrefix}dispatcher:last_poll", $"{_options.KeyPrefix}dispatcher:last_outage"],
                                                                 [startMs, endMs]);

                return (long)result == 1;
            },
            fallback: async () => false,
            operationName: "SeedDispatcherOutage",
            cancellationToken: cancellationToken
        );

    /// <summary>
    /// Converts DateTime to Unix timestamp (seconds since epoch).
    /// </summary>
    private static double GetUnixTimestamp(DateTime dateTime) => new DateTimeOffset(dateTime.ToUniversalTime()).ToUnixTimeSeconds();

    #region Job Caching

    /// <inheritdoc/>
    public Task<bool> CacheJobDetailsAsync(ScheduledJob job, TimeSpan? ttl = null, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var cacheKey = GetJobCacheKey(job.Id);
                    var expiry = ttl ?? TimeSpan.FromHours(24); // Default 24 hours

                    var hashEntries = CachedJobFields.ToFields(job).Select(f => new HashEntry(f.Key, f.Value)).ToArray();

                    // HMSET + EXPIRE in transaction
                    var transaction = _database.CreateTransaction();
                    var setTask = transaction.HashSetAsync(cacheKey, hashEntries);
                    var expireTask = transaction.KeyExpireAsync(cacheKey, expiry);

                    // For external jobs, also create ExternalJobId ? JobId mapping
                    if (job.IsExternal && !string.IsNullOrEmpty(job.ExternalJobId))
                    {
                        var externalMappingKey = GetExternalJobMappingKey(job.ExternalJobId);
                        _ = transaction.StringSetAsync(externalMappingKey, job.Id.ToString(), expiry);
                    }

                    var committed = await transaction.ExecuteAsync();

                    if (committed)
                        _logger.Debug("Job {JobId} cached in Redis with TTL {Ttl}", job.Id, expiry);

                    return committed;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to cache job {JobId}", job.Id);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "CacheJobDetails",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<ScheduledJob> GetCachedJobAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var cacheKey = GetJobCacheKey(jobId);

                    var hashEntries = await _database.HashGetAllAsync(cacheKey);

                    if (hashEntries.Length == 0)
                        return null; // Cache miss

                    return DeserializeJob(hashEntries);
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get cached job {JobId}", jobId);
                    return null;
                }
            },
            fallback: async () => null,
            operationName: "GetCachedJob",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<Dictionary<Guid, ScheduledJob>> GetCachedJobsBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var result = new Dictionary<Guid, ScheduledJob>();
                var jobIdsList = jobIds.ToList();

                if (jobIdsList.IsNullOrEmpty())
                    return result;

                try
                {
                    // PIPELINE: Fire all HashGetAll commands at once
                    var tasks = new List<(Guid JobId, Task<HashEntry[]> Task)>();

                    foreach (var jobId in jobIdsList)
                    {
                        var cacheKey = GetJobCacheKey(jobId);
                        // CommandFlags.FireAndForget allows pipelining
                        tasks.Add((jobId, _database.HashGetAllAsync(cacheKey)));
                    }

                    // ? Wait for all pipeline commands to complete
                    await Task.WhenAll(tasks.Select(t => t.Task));

                    // Deserialize results
                    foreach (var (jobId, task) in tasks)
                    {
                        var hashEntries = await task;

                        if (hashEntries.Length > 0)
                        {
                            var job = DeserializeJob(hashEntries);

                            if (job != null)
                                result[jobId] = job;
                        }
                    }

                    _logger.Debug("Pipeline retrieved {CachedCount}/{TotalCount} jobs from Redis cache", result.Count, jobIdsList.Count);
                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get cached jobs in bulk");
                    return result;
                }
            },
            fallback: async () => [],
            operationName: "GetCachedJobsBulk",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> RemoveCachedJobAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var cacheKey = GetJobCacheKey(jobId);

                    var deleted = await _database.KeyDeleteAsync(cacheKey);

                    if (deleted)
                        _logger.Debug("Job {JobId} removed from cache", jobId);

                    return deleted;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to remove cached job {JobId}", jobId);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "RemoveCachedJob",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<long> RemoveCachedJobsBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var jobIdsList = jobIds.ToList();

                if (jobIdsList.IsNullOrEmpty())
                    return 0L;

                try
                {
                    // Convert to RedisKey array
                    var cacheKeys = jobIdsList.Select(id => (RedisKey)GetJobCacheKey(id)).ToArray();

                    var deleted = await _database.KeyDeleteAsync(cacheKeys);

                    _logger.Debug("Removed {Count}/{Total} jobs from Redis cache (bulk)", deleted, jobIdsList.Count);

                    return deleted;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to bulk remove {Count} jobs from Redis cache", jobIdsList.Count);
                    return 0L;
                }
            },
            fallback: async () => 0L,
            operationName: "RemoveCachedJobsBulk",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> UpdateCachedJobFieldsAsync(Guid jobId, Dictionary<string, object> fieldsToUpdate, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    var cacheKey = GetJobCacheKey(jobId);

                    // Check if key exists
                    var exists = await _database.KeyExistsAsync(cacheKey);

                    if (!exists)
                        return false;

                    // Convert to HashEntry array
                    var entries = fieldsToUpdate.Select(kvp => new HashEntry(kvp.Key, kvp.Value?.ToString() ?? string.Empty)).ToArray();

                    await _database.HashSetAsync(cacheKey, entries);

                    _logger.Debug("Updated {Count} fields for cached job {JobId}", fieldsToUpdate.Count, jobId);

                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to update cached job {JobId}", jobId);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "UpdateCachedJobFields",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<Guid?> GetJobIdByExternalIdAsync(string externalJobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync<Guid?>(
            operation: async () =>
            {
                try
                {
                    if (string.IsNullOrEmpty(externalJobId))
                        return null;

                    var mappingKey = GetExternalJobMappingKey(externalJobId);
                    var value = await _database.StringGetAsync(mappingKey);

                    if (value.IsNullOrEmpty)
                        return null;

                    if (Guid.TryParse(value.ToString(), out var jobId))
                        return jobId;

                    return null;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get job ID for external job {ExternalJobId}", externalJobId);
                    return null;
                }
            },
            fallback: async () => null,
            operationName: "GetJobIdByExternalId",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<Dictionary<string, Guid>> GetJobIdsByExternalIdsBulkAsync(IEnumerable<string> externalJobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var result = new Dictionary<string, Guid>();
                var externalIdsList = externalJobIds.Where(id => !string.IsNullOrEmpty(id)).ToList();

                if (externalIdsList.IsNullOrEmpty())
                    return result;

                try
                {
                    // PIPELINE: Fire all StringGet commands at once
                    var tasks = new List<(string ExternalId, Task<RedisValue> Task)>();

                    foreach (var externalId in externalIdsList)
                    {
                        var mappingKey = GetExternalJobMappingKey(externalId);
                        tasks.Add((externalId, _database.StringGetAsync(mappingKey)));
                    }

                    await Task.WhenAll(tasks.Select(t => t.Task));

                    foreach (var (externalId, task) in tasks)
                    {
                        var value = await task;
                        if (!value.IsNullOrEmpty && Guid.TryParse(value.ToString(), out var jobId))
                            result[externalId] = jobId;
                    }

                    _logger.Debug("Pipeline retrieved {Count}/{Total} external job mappings from Redis", result.Count, externalIdsList.Count);
                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get job IDs for external jobs in bulk");
                    return result;
                }
            },
            fallback: async () => [],
            operationName: "GetJobIdsByExternalIdsBulk",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task SetExternalJobIdMappingAsync(string externalJobId, Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync<bool>(
            operation: async () =>
            {
                try
                {
                    if (string.IsNullOrEmpty(externalJobId))
                        return false;

                    var mappingKey = GetExternalJobMappingKey(externalJobId);
                    await _database.StringSetAsync(mappingKey, jobId.ToString());

                    _logger.Debug("Set external job mapping: {ExternalJobId} → {JobId}", externalJobId, jobId);
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to set external job mapping for {ExternalJobId}", externalJobId);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "SetExternalJobIdMapping",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task SetExternalJobIdMappingsBulkAsync(Dictionary<string, Guid> mappings, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync<bool>(
            operation: async () =>
            {
                if (mappings.IsNullOrEmpty())
                    return true;

                try
                {
                    // PIPELINE: Fire all StringSet commands at once
                    var tasks = new List<Task>();

                    foreach (var (externalId, jobId) in mappings)
                    {
                        if (string.IsNullOrEmpty(externalId))
                            continue;

                        var mappingKey = GetExternalJobMappingKey(externalId);
                        tasks.Add(_database.StringSetAsync(mappingKey, jobId.ToString()));
                    }

                    await Task.WhenAll(tasks);

                    _logger.Debug("Pipeline set {Count} external job mappings in Redis", mappings.Count);
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to set external job mappings in bulk");
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "SetExternalJobIdMappingsBulk",
            cancellationToken: cancellationToken
        );

    /// <summary>
    /// Gets the Redis cache key for a job.
    /// </summary>
    private string GetJobCacheKey(Guid jobId) => $"{_options.KeyPrefix}job:{jobId}";

    /// <summary>
    /// Gets the Redis key for external job ID to internal job ID mapping.
    /// </summary>
    private string GetExternalJobMappingKey(string externalJobId) => $"{_options.KeyPrefix}external:{externalJobId}";

    /// <inheritdoc cref="CachedJobFields.FormatGuidList"/>
    public static string FormatGuidList(IEnumerable<Guid> ids) => CachedJobFields.FormatGuidList(ids);

    /// <inheritdoc cref="CachedJobFields.ParseGuidList"/>
    public static List<Guid> ParseGuidList(string value) => CachedJobFields.ParseGuidList(value);

    /// <summary>
    /// Deserializes a job from Redis Hash entries.
    /// </summary>
    private ScheduledJob DeserializeJob(HashEntry[] hashEntries)
    {
        try
        {
            return CachedJobFields.FromFields(hashEntries.ToDictionary(e => e.Name.ToString(), e => e.Value.ToString()));
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to deserialize job from Redis Hash");
            return null;
        }
    }

    #endregion

    #region Running Job Tracking

    /// <inheritdoc/>
    public Task<bool> TryMarkJobAsRunningAsync(Guid jobId, Guid correlationId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    // SADD returns true if added, false if already exists
                    var added = await _database.SetAddAsync(RunningJobsKey, jobId.ToString());

                    if (added)
                    {
                        _logger.Debug("Job {JobId} marked as running (CorrelationId: {CorrelationId})", jobId, correlationId);
                    }
                    else
                    {
                        _logger.Debug("Job {JobId} already running, cannot mark again (CorrelationId: {CorrelationId})", jobId, correlationId);
                    }

                    return added;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to mark job {JobId} as running", jobId);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "TryMarkJobAsRunning",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task MarkJobAsRunningAsync(Guid jobId, Guid correlationId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    // Non-atomic version - use TryMarkJobAsRunningAsync for atomic check-and-set
                    await _database.SetAddAsync(RunningJobsKey, jobId.ToString());

                    _logger.Debug("Job {JobId} marked as running (CorrelationId: {CorrelationId})", jobId, correlationId);

                    return true; // Return değeri olmadığı için dummy return
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to mark job {JobId} as running", jobId);
                    throw;
                }
            },
            fallback: async () => true, // void method için dummy fallback
            operationName: "MarkJobAsRunning",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> MarkJobAsCompletedAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    await _database.SetRemoveAsync(RunningJobsKey, jobId.ToString());

                    _logger.Debug("Job {JobId} marked as completed", jobId);

                    return true;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to mark job {JobId} as completed", jobId);
                    throw;
                }
            },
            fallback: async () => false, // Circuit breaker open - Redis unavailable
            operationName: "MarkJobAsCompleted",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<bool> IsJobRunningAsync(Guid jobId, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                try
                {
                    return await _database.SetContainsAsync(RunningJobsKey, jobId.ToString());
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to check if job {JobId} is running", jobId);
                    return false;
                }
            },
            fallback: async () => false,
            operationName: "IsJobRunning",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<HashSet<Guid>> GetAllRunningJobIdsAsync(CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var result = new HashSet<Guid>();

                await foreach (var member in _database.SetScanAsync(RunningJobsKey, pageSize: 500))
                {
                    if (member.HasValue && Guid.TryParse(member.ToString(), out var jobId))
                        result.Add(jobId);
                }

                return result;
            },
            fallback: async () => [],
            operationName: "GetAllRunningJobIds",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<long> RemoveRunningJobsAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var values = jobIds.Select(id => (RedisValue)id.ToString()).ToArray();

                if (values.Length == 0)
                    return 0L;

                return await _database.SetRemoveAsync(RunningJobsKey, values);
            },
            fallback: async () => 0L,
            operationName: "RemoveRunningJobs",
            cancellationToken: cancellationToken
        );

    /// <inheritdoc/>
    public Task<HashSet<Guid>> GetRunningJobIdsAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => _circuitBreaker.ExecuteAsync(
            operation: async () =>
            {
                var result = new HashSet<Guid>();
                var jobIdsList = jobIds.ToList();

                if (jobIdsList.IsNullOrEmpty())
                    return result;

                try
                {
                    // ? PIPELINE: Fire all SetContains commands at once
                    var tasks = new List<(Guid JobId, Task<bool> Task)>();

                    foreach (var jobId in jobIdsList)
                        tasks.Add((jobId, _database.SetContainsAsync(RunningJobsKey, jobId.ToString())));

                    // ? Wait for all pipeline commands to complete
                    await Task.WhenAll(tasks.Select(t => t.Task));

                    // Collect results
                    foreach (var (jobId, task) in tasks)
                    {
                        if (await task)
                            result.Add(jobId);
                    }

                    _logger.Debug("Pipeline checked {Total} jobs, {Running} are running", jobIdsList.Count, result.Count);
                    return result;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Failed to get running job IDs");
                    return result;
                }
            },
            fallback: async () => [],
            operationName: "GetRunningJobIds",
            cancellationToken: cancellationToken
        );

    #endregion
}
