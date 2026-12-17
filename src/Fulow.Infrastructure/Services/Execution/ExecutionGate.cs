using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Fulow.Application.Execution;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Domain;
using Fulow.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Fulow.Sdk.Utils;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fulow.Infrastructure.Services.Execution;

/// <summary>
/// The outcome of the gate for one run.
/// </summary>
/// <param name="Verdict">What to do with the run.</param>
/// <param name="Reason">Why it does not go now; null when it does.</param>
/// <param name="ToCancel">Active runs to cancel before it goes (CancelInProgress).</param>
public sealed record GateResult(GateVerdict Verdict, string Reason = null, IReadOnlyList<JobOccurrence> ToCancel = null)
{
    /// <summary>
    /// Whether the run is sent to a worker now.
    /// </summary>
    public bool Sends => Verdict is GateVerdict.Admit or GateVerdict.AdmitAndCancelOldest;

    /// <summary>
    /// The occurrence no longer waits for anything (it was cancelled, or another instance took it).
    /// </summary>
    public bool Gone { get; init; }
}

/// <summary>
/// Decides, under a lock of the scope, whether a run of a job that uses concurrency keys, groups or rate limits may go to
/// its worker now. Runs that wait stay Queued with <see cref="JobOccurrence.HoldReason"/> and a <see cref="HeldDispatch"/>
/// row; <see cref="ExecutionGateReleaseService"/> sends them later.
/// </summary>
public interface IExecutionGate
{
    /// <summary>
    /// Decides one run and records the decision on its occurrence.
    /// </summary>
    /// <param name="job">The job as it is about to be sent (with the run's job data).</param>
    /// <param name="occurrenceId">The occurrence of the run. It must be stored already.</param>
    /// <param name="fromHold">Whether the run comes from the waiting list. Such a run is claimed: two instances never both send it.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<GateResult> EnterAsync(ScheduledJob job, Guid occurrenceId, bool fromHold, CancellationToken cancellationToken);

    /// <summary>
    /// Puts a run back on the waiting list after it was admitted but could not be published.
    /// </summary>
    Task RequeueAsync(ScheduledJob job, Guid occurrenceId, string reason, CancellationToken cancellationToken);
}

/// <inheritdoc/>
public sealed class ExecutionGate(IServiceScopeFactory scopeFactory,
                                  IStatsStore statsStore,
                                  IMemoryCache cache,
                                  IEnumerable<IRateLimitGate> rateLimitGates,
                                  ILoggerFactory loggerFactory) : IExecutionGate
{
    /// <summary>
    /// How the job of a waiting run is stored.
    /// </summary>
    internal static readonly JsonSerializerOptions JobJson = new()
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly IStatsStore _statsStore = statsStore;
    private readonly IMemoryCache _cache = cache;
    private readonly IRateLimitGate _rateLimits = rateLimitGates.FirstOrDefault();
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<ExecutionGate>();

    /// <inheritdoc/>
    public async Task<GateResult> EnterAsync(ScheduledJob job, Guid occurrenceId, bool fromHold, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var usesConcurrency = ConcurrencyRules.UsesConcurrencyGate(job);
        var keyValue = usesConcurrency ? ConcurrencyRules.EvaluateKey(job.ConcurrencyKey, job.JobData) : null;
        var scopeName = usesConcurrency ? ConcurrencyRules.Scope(job.Id, keyValue) : null;
        var groupName = ConcurrencyRules.GroupScope(job.ProjectId, job.ConcurrencyGroup);
        var groupLimit = groupName == null ? null : await GetGroupLimitAsync(db, job.ProjectId, job.ConcurrencyGroup, cancellationToken);

        // The retrying strategy of PostgreSQL refuses a transaction started outside it, so the whole decision runs inside it.
        var committed = false;
        var finalVerdict = GateVerdict.Admit;
        List<JobOccurrence> finalVictims = null;

        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            committed = false;

            await using var tx = await db.Database.BeginTransactionAsync(ct);

            // Locks in one order, so two runs that share a scope and a group never wait for each other the other way round.
            foreach (var lockName in new[] { scopeName, groupName }.Where(n => n != null).Distinct().Order(StringComparer.Ordinal))
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({"gate:" + lockName}, 0))", ct);

            var occurrence = await db.JobOccurrences.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(o => o.Id == occurrenceId, ct);

            if (occurrence == null || occurrence.Status != JobOccurrenceStatus.Queued)
            {
                // Cancelled while it waited, or deleted: nothing to send, and its waiting row goes.
                if (fromHold)
                    await db.HeldDispatches.Where(h => h.OccurrenceId == occurrenceId).ExecuteDeleteAsync(ct);

                await tx.CommitAsync(ct);

                return new GateResult(GateVerdict.Cancel, "The run is no longer queued.") { Gone = true };
            }

            if (fromHold && !await db.HeldDispatches.AnyAsync(h => h.OccurrenceId == occurrenceId, ct))
            {
                await tx.CommitAsync(ct);
                return new GateResult(GateVerdict.Cancel, "Another instance released the run.") { Gone = true };
            }

            var now = DateTime.UtcNow;
            var verdict = GateVerdict.Admit;
            string reason = null;
            List<JobOccurrence> victims = null;

            if (usesConcurrency)
            {
                var scopeLimit = Math.Max(1, job.MaxConcurrentRuns ?? 1);
                var activeInScope = await ActiveRuns(db, occurrenceId).CountAsync(o => o.ConcurrencyScope == scopeName, ct);
                var activeInGroup = groupName == null ? 0
                    : await ActiveRuns(db, occurrenceId).CountAsync(o => o.ConcurrencyGroup == groupName, ct)
                      + await db.WorkflowRuns.IgnoreQueryFilters().CountAsync(r => r.ConcurrencyGroup == groupName && r.Status == WorkflowStatus.Running, ct);

                // A new run does not overtake runs that already wait for the same scope or group.
                var waitingAhead = !fromHold && await db.HeldDispatches.AnyAsync(h => h.OccurrenceId != occurrenceId && (h.Scope == scopeName || (groupName != null && h.GroupScope == groupName)), ct);

                verdict = ConcurrencyRules.Decide(job.ConcurrentExecutionPolicy, activeInScope, scopeLimit, activeInGroup, groupLimit, waitingAhead);

                reason = verdict switch
                {
                    GateVerdict.Hold when groupLimit is int g && activeInGroup >= g => $"Waiting for a slot in concurrency group '{job.ConcurrencyGroup}' ({activeInGroup}/{g} active).",
                    GateVerdict.Hold when waitingAhead && activeInScope < scopeLimit => "Waiting behind older runs of the same concurrency key.",
                    GateVerdict.Hold => $"Waiting for a concurrency slot{KeyText(keyValue)} ({activeInScope}/{scopeLimit} active).",
                    GateVerdict.Skip => $"Skipped: {activeInScope} run(s){KeyText(keyValue)} already active (limit {scopeLimit}, policy Skip).",
                    GateVerdict.Cancel => $"Cancelled: {activeInScope} run(s){KeyText(keyValue)} already active (limit {scopeLimit}, policy CancelNewest).",
                    _ => null,
                };

                if (verdict == GateVerdict.AdmitAndCancelOldest)
                {
                    var excess = activeInScope - scopeLimit + 1;

                    victims = excess <= 0 ? [] : await ActiveRuns(db, occurrenceId).AsTracking().Where(o => o.ConcurrencyScope == scopeName)
                                                                                    .OrderBy(o => o.CreatedAt)
                                                                                    .Take(excess)
                                                                                    .ToListAsync(ct);

                    if (victims.Count == 0)
                        verdict = GateVerdict.Admit;
                }
            }

            // Rate limits are spent only by a run that is going now; a retry spends again, since it calls the API again.
            if (verdict is GateVerdict.Admit or GateVerdict.AdmitAndCancelOldest && _rateLimits != null && job.RateLimits is { Count: > 0 })
            {
                var rate = await _rateLimits.TryConsumeAsync(job, ct);

                if (!rate.Allowed)
                {
                    verdict = GateVerdict.Hold;
                    victims = null;
                    reason = rate.Reason;
                    now = DateTime.UtcNow;

                    occurrence.ConcurrencyScope = scopeName;
                    occurrence.ConcurrencyGroup = groupName;

                    await HoldAsync(db, job, occurrence, scopeName, groupName, reason, rate.RetryAt ?? now.AddSeconds(1), fromHold, ct);
                    // Without this the hold is lost: the run stays queued with no waiting row, and nothing ever sends it.
                    await db.SaveChangesAsync(ct);
                    await tx.CommitAsync(ct);

                    return new GateResult(GateVerdict.Hold, reason);
                }
            }

            occurrence.ConcurrencyScope = scopeName;
            occurrence.ConcurrencyGroup = groupName;

            switch (verdict)
            {
                case GateVerdict.Admit:
                case GateVerdict.AdmitAndCancelOldest:
                    var wasHeld = occurrence.HoldReason != null;

                    occurrence.HoldReason = null;

                    if (fromHold)
                        await db.HeldDispatches.Where(h => h.OccurrenceId == occurrenceId).ExecuteDeleteAsync(ct);

                    if (wasHeld)
                        db.JobOccurrenceLogs.Add(NewLog(occurrence, now, "Information", "Released: the run goes to its worker now."));

                    if (victims is { Count: > 0 })
                    {
                        db.JobOccurrenceLogs.Add(NewLog(occurrence, now, "Information", $"Cancelling {victims.Count} older run(s) of the same concurrency key (policy CancelInProgress)."));

                        foreach (var victim in victims.Where(v => v.Status == JobOccurrenceStatus.Queued))
                            Finish(db, victim, JobOccurrenceStatus.Cancelled, $"Cancelled: a newer run of the same concurrency key started ({occurrence.Id}).", now);
                    }

                    break;

                case GateVerdict.Hold:
                    await HoldAsync(db, job, occurrence, scopeName, groupName, reason, now, fromHold, ct);
                    break;

                case GateVerdict.Skip:
                    Finish(db, occurrence, JobOccurrenceStatus.Skipped, reason, now);

                    if (fromHold)
                        await db.HeldDispatches.Where(h => h.OccurrenceId == occurrenceId).ExecuteDeleteAsync(ct);

                    break;

                case GateVerdict.Cancel:
                    Finish(db, occurrence, JobOccurrenceStatus.Cancelled, reason, now);

                    if (fromHold)
                        await db.HeldDispatches.Where(h => h.OccurrenceId == occurrenceId).ExecuteDeleteAsync(ct);

                    break;
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);

            committed = true;
            finalVerdict = verdict;
            finalVictims = victims;

            return new GateResult(verdict, reason, victims?.Where(v => v.Status == JobOccurrenceStatus.Running).ToList());
        }, cancellationToken);

        if (committed)
            await MoveCountersAsync(finalVerdict, finalVictims);

        return result;
    }

    /// <inheritdoc/>
    public async Task RequeueAsync(ScheduledJob job, Guid occurrenceId, string reason, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var occurrence = await db.JobOccurrences.IgnoreQueryFilters().AsTracking().FirstOrDefaultAsync(o => o.Id == occurrenceId && o.Status == JobOccurrenceStatus.Queued, cancellationToken);

        if (occurrence == null)
            return;

        await HoldAsync(db, job, occurrence, occurrence.ConcurrencyScope, occurrence.ConcurrencyGroup, reason, DateTime.UtcNow.AddSeconds(5), fromHold: false, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Runs that occupy a slot: sent to a worker (Queued without a hold) or running. Workflow steps count once the engine
    /// has dispatched them.
    /// </summary>
    private static IQueryable<JobOccurrence> ActiveRuns(FulowDbContext db, Guid except)
        => db.JobOccurrences.IgnoreQueryFilters()
                            .Where(o => o.Id != except
                                     && (o.Status == JobOccurrenceStatus.Running || (o.Status == JobOccurrenceStatus.Queued && o.HoldReason == null))
                                     && (o.WorkflowRunId == null || o.StepStatus == WorkflowStepStatus.Running));

    private static async Task HoldAsync(FulowDbContext db, ScheduledJob job, JobOccurrence occurrence, string scopeName, string groupName, string reason, DateTime releaseAfter, bool fromHold, CancellationToken cancellationToken)
    {
        var firstTime = occurrence.HoldReason == null;

        occurrence.HoldReason = Truncate(reason, 300);

        var held = await db.HeldDispatches.AsTracking().FirstOrDefaultAsync(h => h.OccurrenceId == occurrence.Id, cancellationToken);

        if (held == null)
        {
            db.HeldDispatches.Add(new HeldDispatch
            {
                OccurrenceId = occurrence.Id,
                ProjectId = occurrence.ProjectId,
                JobId = job.Id,
                Scope = scopeName,
                GroupScope = groupName,
                Policy = job.ConcurrentExecutionPolicy,
                Job = JsonSerializer.Serialize(Snapshot(job), JobJson),
                Reason = occurrence.HoldReason,
                ReleaseAfter = releaseAfter,
                CreatedAt = occurrence.CreatedAt,
            });
        }
        else
        {
            held.Reason = occurrence.HoldReason;
            held.ReleaseAfter = releaseAfter;
        }

        // One line when it starts to wait, not one per look.
        if (firstTime && !fromHold)
            db.JobOccurrenceLogs.Add(NewLog(occurrence, DateTime.UtcNow, "Information", occurrence.HoldReason));
    }

    private static void Finish(FulowDbContext db, JobOccurrence occurrence, JobOccurrenceStatus status, string reason, DateTime now)
    {
        occurrence.StatusChangeLogs ??= [];
        occurrence.StatusChangeLogs.Add(new OccurrenceStatusChangeLog { Timestamp = now, From = occurrence.Status, To = status });
        // StatusChangeLogs is a JSON column: a new list makes EF write it.
        occurrence.StatusChangeLogs = [.. occurrence.StatusChangeLogs];
        occurrence.Status = status;
        occurrence.HoldReason = null;
        occurrence.EndTime = now;

        if (status == JobOccurrenceStatus.Skipped)
            occurrence.Result = reason;
        else
            occurrence.Exception = reason;

        if (occurrence.WorkflowRunId != null)
            occurrence.StepStatus = status == JobOccurrenceStatus.Skipped ? WorkflowStepStatus.Skipped : WorkflowStepStatus.Cancelled;

        db.JobOccurrenceLogs.Add(NewLog(occurrence, now, "Warning", reason));
    }

    private async Task MoveCountersAsync(GateVerdict verdict, List<JobOccurrence> victims)
    {
        try
        {
            if (verdict == GateVerdict.Skip)
                await _statsStore.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Skipped, CancellationToken.None);
            else if (verdict == GateVerdict.Cancel)
                await _statsStore.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Cancelled, CancellationToken.None);

            foreach (var _ in victims?.Where(v => v.Status == JobOccurrenceStatus.Cancelled) ?? [])
                await _statsStore.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Cancelled, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Failed to update status counters after a gate decision (non-critical)");
        }
    }

    private async Task<int?> GetGroupLimitAsync(FulowDbContext db, int projectId, string group, CancellationToken cancellationToken)
    {
        var name = group.Trim().ToLowerInvariant();

        return await _cache.GetOrCreateAsync($"gate:group:{projectId}:{name}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(10);

            var limit = await db.ConcurrencyLimits.IgnoreQueryFilters()
                                .Where(l => l.ProjectId == projectId && l.Name == name)
                                .Select(l => (int?)l.MaxRuns)
                                .FirstOrDefaultAsync(cancellationToken);

            if (limit == null)
                _logger.Warning("Concurrency group '{Group}' of project {ProjectId} is not defined; its runs are limited by their own keys only.", name, projectId);

            return limit;
        });
    }

    /// <summary>
    /// The job without navigations, as it is stored for a waiting run.
    /// </summary>
    internal static ScheduledJob Snapshot(ScheduledJob job)
    {
        var copy = (ScheduledJob)job.GetType().GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(job, null);

        copy.Occurrences = null;
        copy.FailedOccurrences = null;

        return copy;
    }

    private static JobOccurrenceLog NewLog(JobOccurrence occurrence, DateTime now, string level, string message) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = occurrence.ProjectId,
        OccurrenceId = occurrence.Id,
        Timestamp = now,
        Level = level,
        Message = message,
        Category = "Concurrency",
    };

    private static string KeyText(string keyValue) => keyValue == null ? string.Empty : $" for key '{Truncate(keyValue, 80)}'";

    private static string Truncate(string text, int max) => text == null || text.Length <= max ? text : text[..(max - 1)] + "…";
}
