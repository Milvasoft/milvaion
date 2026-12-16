using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Execution;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Spends the rate limits a job names, from the counters of its project.
/// </summary>
public sealed class RateLimitGate(IServiceScopeFactory scopeFactory, IRateLimitCounters counters, IMemoryCache cache, ILoggerFactory loggerFactory) : IRateLimitGate, IRateLimitSpender
{
    private static readonly TimeSpan _definitionsTtl = TimeSpan.FromSeconds(10);

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<RateLimitGate>();

    /// <inheritdoc/>
    public Task<RateLimitDecision> TryConsumeAsync(ScheduledJob job, CancellationToken cancellationToken)
        => TryConsumeAsync(job.ProjectId, job.RateLimits, job.JobData, $"job {job.Id}", cancellationToken);

    /// <inheritdoc/>
    public async Task<RateLimitDecision> TryConsumeAsync(int projectId, IEnumerable<RateLimitUse> uses, string input, string owner, CancellationToken cancellationToken, bool literalKeys = false)
    {
        var definitions = await GetDefinitionsAsync(projectId, cancellationToken);
        var takes = RateLimitRules.Takes(projectId, uses, definitions, input, out var unknown, literalKeys);

        // A name with no limit behind it does not hold runs back; a typo would otherwise stop the job for good.
        if (unknown.Count > 0)
            _logger.Warning("Rate limit(s) {Names} of {Owner} do not exist in project {ProjectId}; they are not applied.", string.Join(", ", unknown), owner, projectId);

        if (takes.Count == 0)
            return new RateLimitDecision(true);

        var result = await counters.TryTakeAsync(takes, DateTime.UtcNow, cancellationToken);

        return result.Allowed
            ? new RateLimitDecision(true)
            : new RateLimitDecision(false, RateLimitRules.WaitReason(result), result.RetryAt);
    }

    /// <inheritdoc/>
    public void Invalidate(int projectId) => cache.Remove(CacheKey(projectId));

    private async Task<IReadOnlyDictionary<string, RateLimit>> GetDefinitionsAsync(int projectId, CancellationToken cancellationToken)
    {
        if (cache.TryGetValue(CacheKey(projectId), out IReadOnlyDictionary<string, RateLimit> cached))
            return cached;

        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var limits = await db.RateLimits.IgnoreQueryFilters()
                                        .AsNoTracking()
                                        .Where(l => l.ProjectId == projectId)
                                        .ToDictionaryAsync(l => l.Name, StringComparer.Ordinal, cancellationToken);

        cache.Set(CacheKey(projectId), (IReadOnlyDictionary<string, RateLimit>)limits, _definitionsTtl);

        return limits;
    }

    private static string CacheKey(int projectId) => $"rate-limits:{projectId}";
}
