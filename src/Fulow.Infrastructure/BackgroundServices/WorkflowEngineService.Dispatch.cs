using Cronos;
using Milvasoft.BulkExtensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.TriggerWorkflow;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Messaging;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Application.Interfaces.Workflows;
using Fulow.Application.Dtos.AlertingDtos;
using Fulow.Application.Execution;
using Fulow.Application.Utils.Scheduling;
using Fulow.Application.Workflows;
using Fulow.Infrastructure.BackgroundServices.Base;
using Fulow.Infrastructure.Persistence;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Infrastructure.Services.Workflows;
using Fulow.Infrastructure.Services.Redis;
using Fulow.Infrastructure.Telemetry;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Fulow.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.BackgroundServices;

/// <content>
/// Saving, counting and publishing the steps that start.
/// </content>
public partial class WorkflowEngineService
{
    /// <summary>
    /// Limits of the shared concurrency groups the runs belong to, and how many runs of each group are active outside them:
    /// running runs of other workflows and active job runs of the group.
    /// </summary>
    private static async Task<(Dictionary<string, int> Limits, Dictionary<string, int> ActiveElsewhere)> LoadConcurrencyGroupsAsync(FulowDbContext dbContext, IEnumerable<WorkflowRun> runs, CancellationToken cancellationToken)
    {
        var all = runs.ToList();
        var groups = all.Select(WorkflowOverlap.GroupOf).Where(g => g != null).Distinct().ToList();

        if (groups.Count == 0)
            return ([], []);

        var names = groups.Select(g => (ProjectId: int.Parse(g[..g.IndexOf(':')], System.Globalization.CultureInfo.InvariantCulture), Name: g[(g.IndexOf(':') + 1)..])).ToList();
        var projectIds = names.Select(n => n.ProjectId).Distinct().ToList();
        var plainNames = names.Select(n => n.Name).Distinct().ToList();

        var limits = (await dbContext.ConcurrencyLimits.IgnoreQueryFilters().AsNoTracking()
                                     .Where(l => projectIds.Contains(l.ProjectId) && plainNames.Contains(l.Name))
                                     .Select(l => new { l.ProjectId, l.Name, l.MaxRuns })
                                     .ToListAsync(cancellationToken))
                     .ToDictionary(l => Application.Execution.ConcurrencyRules.GroupScope(l.ProjectId, l.Name), l => l.MaxRuns);

        if (limits.Count == 0)
            return ([], []);

        var known = all.Select(r => r.Id).ToList();
        var limited = limits.Keys.ToList();

        var otherWorkflowRuns = await dbContext.WorkflowRuns.IgnoreQueryFilters().AsNoTracking()
                                               .Where(r => r.Status == WorkflowStatus.Running && r.ConcurrencyGroup != null && limited.Contains(r.ConcurrencyGroup) && !known.Contains(r.Id))
                                               .GroupBy(r => r.ConcurrencyGroup)
                                               .Select(g => new { g.Key, Count = g.Count() })
                                               .ToListAsync(cancellationToken);

        var jobRuns = await dbContext.JobOccurrences.IgnoreQueryFilters().AsNoTracking()
                                     .Where(o => o.ConcurrencyGroup != null && limited.Contains(o.ConcurrencyGroup)
                                              && (o.Status == JobOccurrenceStatus.Running || (o.Status == JobOccurrenceStatus.Queued && o.HoldReason == null))
                                              && (o.WorkflowRunId == null || o.StepStatus == WorkflowStepStatus.Running))
                                     .GroupBy(o => o.ConcurrencyGroup)
                                     .Select(g => new { g.Key, Count = g.Count() })
                                     .ToListAsync(cancellationToken);

        var elsewhere = new Dictionary<string, int>();

        foreach (var item in otherWorkflowRuns.Concat(jobRuns))
            elsewhere[item.Key] = elsewhere.GetValueOrDefault(item.Key) + item.Count;

        return (limits, elsewhere);
    }

    private sealed record StepDispatch(WorkflowRun Run, JobOccurrence Occurrence, WorkflowStepDefinition StepDef, ScheduledJob Job, string JobData);

    /// <summary>The status an execution counted as, and whether it was dispatched before.</summary>
    private sealed record CountedStatus(JobOccurrenceStatus Status, bool Rerun);

    /// <summary>
    /// The dashboard counters of executions that are dispatched now: a first dispatch is counted, a rerun moves the
    /// execution from what it counted as.
    /// </summary>
    internal static (int New, List<(JobOccurrenceStatus From, JobOccurrenceStatus To)> Moves) CountDispatches(IEnumerable<(JobOccurrenceStatus Before, bool Rerun, JobOccurrenceStatus Now)> dispatched)
    {
        var count = 0;
        var moves = new List<(JobOccurrenceStatus, JobOccurrenceStatus)>();

        foreach (var (before, rerun, now) in dispatched)
        {
            if (!rerun && before == JobOccurrenceStatus.Queued)
                count++;
            else if (before != now)
                moves.Add((before, now));
        }

        return (count, moves);
    }

    /// <summary>Moves dashboard counters in the background; they are not worth failing a pass over.</summary>
    private void MoveCounters(List<(JobOccurrenceStatus From, JobOccurrenceStatus To)> moves, int newQueued = 0, int newFailed = 0)
    {
        if (moves.Count == 0 && newQueued == 0 && newFailed == 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                if (newQueued + newFailed > 0)
                    await _redisStatsService.IncrementTotalOccurrencesAsync(newQueued + newFailed, CancellationToken.None);

                if (newQueued > 0)
                    await _redisStatsService.IncrementStatusCounterAsync(JobOccurrenceStatus.Queued, newQueued, CancellationToken.None);

                if (newFailed > 0)
                    await _redisStatsService.IncrementStatusCounterAsync(JobOccurrenceStatus.Failed, newFailed, CancellationToken.None);

                foreach (var (from, to) in moves)
                    await _redisStatsService.UpdateStatusCountersAsync(from, to, CancellationToken.None);
            }
            catch
            {
                // Non-critical: the periodic sync repairs the counters.
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// Sets the step occurrences to Queued/Running and stores their dispatch logs, in the caller's transaction.
    /// </summary>
    /// <returns>The dispatches to publish once the transaction is committed.</returns>
    private static async Task<List<StepDispatch>> SaveDispatchesAsync(FulowDbContext dbContext, List<StepDispatch> dispatches, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var logs = new List<JobOccurrenceLog>(dispatches.Count);

        foreach (var (run, occ, stepDef, job, _) in dispatches)
        {
            occ.Status = JobOccurrenceStatus.Queued;
            occ.StepStatus = WorkflowStepStatus.Running;
            // The occurrence was created with the run, possibly long before (scheduled run, waiting dependencies, retry-after);
            // the zombie detector counts a queued step's age from this instead of CreatedAt.
            occ.LastHeartbeat = now;
            // A rerun (retry-after) still carries the timing of the attempt before it.
            occ.EndTime = null;
            occ.DurationMs = null;
            occ.JobName = job.JobNameInWorker;
            occ.JobDisplayName = job.DisplayName;
            occ.ZombieTimeoutMinutes = job.ZombieTimeoutMinutes;
            occ.JobVersion = job.Version;
            occ.ExecutionTimeoutSeconds = stepDef.Policy?.TimeoutSeconds ?? job.ExecutionTimeoutSeconds;

            logs.Add(new JobOccurrenceLog
            {
                Id = Guid.CreateVersion7(),
                ProjectId = occ.ProjectId,
                OccurrenceId = occ.Id,
                Timestamp = now,
                Level = "Information",
                Message = $"Workflow step '{stepDef.StepName}' dispatched (Run: {run.Id})",
                Category = "WorkflowEngine",
                Data = new Dictionary<string, object>
                {
                    ["WorkflowRunId"] = run.Id.ToString(),
                    ["WorkflowStepId"] = stepDef.Id.ToString(),
                    ["StepName"] = stepDef.StepName,
                    ["RetryCount"] = occ.StepRetryCount,
                }
            });
        }

        // A step that completed in the meantime must not be set back to Queued or published again.
        var rejected = (await dbContext.BulkUpdateGuardedAsync(dispatches.Select(d => d.Occurrence).ToList(),
                                                               static (_, row) => IsStepRowWritable(row),
                                                               bc => bc.PropertiesToInclude = bc.PropertiesToIncludeOnUpdate = _stepOccurrenceDispatchProps,
                                                               cancellationToken)).Select(o => o.Id).ToHashSet();

        if (rejected.Count > 0)
        {
            dispatches = [.. dispatches.Where(d => !rejected.Contains(d.Occurrence.Id))];
            logs.RemoveAll(l => rejected.Contains(l.OccurrenceId));
        }

        await dbContext.BulkInsertAsync(logs, cancellationToken: cancellationToken);

        return dispatches;
    }

    /// <summary>
    /// Publishes committed dispatches. Steps that could not be published are set to Failed in a single pass.
    /// </summary>
    /// <returns>Occurrences that could not be published.</returns>
    private async Task<List<JobOccurrence>> PublishStepsAsync(FulowDbContext dbContext, IJobOccurrenceEventPublisher eventPublisher, List<StepDispatch> dispatches, IReadOnlyDictionary<Guid, CountedStatus> countedBefore, CancellationToken cancellationToken)
    {
        var failedOccurrences = new List<JobOccurrence>();
        var succeededOccurrences = new List<JobOccurrence>();

        for (var i = 0; i < dispatches.Count; i++)
        {
            var (run, occ, stepDef, job, jobData) = dispatches[i];

            var jobForDispatch = CreateDispatchJob(job, occ, jobData, stepDef.Policy, run.Workflow?.MaxStepRetries ?? 0, stepDef.RateLimits);

            bool published;
            var failureMessage = WorkflowStepRetry.PublishFailedError;

            try
            {
                // Not cancelled: a publish that went out but is reported as cancelled would be published again by the next pass.
                published = await _rabbitMQPublisher.PublishJobAsync(jobForDispatch, occ.Id, CancellationToken.None);
            }
            catch (SecretResolutionException ex)
            {
                published = false;
                failureMessage = ex.Message;
            }

            if (!published)
            {
                occ.StepStatus = WorkflowStepStatus.Failed;
                occ.Exception = failureMessage;
                occ.Status = JobOccurrenceStatus.Failed;
                failedOccurrences.Add(occ);
            }
            else
            {
                succeededOccurrences.Add(occ);
                _logger.Debug("Dispatched workflow step '{StepName}' for run {RunId}, occurrence {OccurrenceId}", stepDef.StepName, run.Id, occ.Id);
            }
        }

        if (failedOccurrences.Count > 0)
            await dbContext.BulkUpdateAsync(failedOccurrences, bc => bc.PropertiesToInclude = bc.PropertiesToIncludeOnUpdate = _stepOccurrenceFailProps, cancellationToken: cancellationToken);

        CountedStatus BeforeOf(JobOccurrence occ) => countedBefore.GetValueOrDefault(occ.Id) ?? new CountedStatus(JobOccurrenceStatus.Queued, false);

        var queued = CountDispatches(succeededOccurrences.Select(o => (BeforeOf(o).Status, BeforeOf(o).Rerun, JobOccurrenceStatus.Queued)));
        var failed = CountDispatches(failedOccurrences.Select(o => (BeforeOf(o).Status, BeforeOf(o).Rerun, JobOccurrenceStatus.Failed)));

        MoveCounters([.. queued.Moves, .. failed.Moves], queued.New, failed.New);

        if (succeededOccurrences.Count > 0)
        {
            var published = succeededOccurrences.Select(o => (Guid?)o.Id).ToArray();
            var now = DateTime.UtcNow;

            // From here on a pass that finds the step does not publish it again.
            await dbContext.Database.ExecuteSqlAsync($"""UPDATE "WorkflowStepRuns" SET "PublishedAt" = {now} WHERE "OccurrenceId" = ANY({published}) AND "PublishedAt" IS NULL""", CancellationToken.None);
        }

        if (succeededOccurrences.Count > 0)
        {
            if (eventPublisher != null)
                await eventPublisher.PublishOccurrenceCreatedAsync(succeededOccurrences, _logger, cancellationToken);
        }

        return failedOccurrences;
    }

    /// <summary>
    /// The job as it is published for a step.
    /// </summary>
    /// <param name="job">The job of the step.</param>
    /// <param name="occurrence">The occurrence of the step.</param>
    /// <param name="jobData">The data of this dispatch.</param>
    /// <param name="policy">The step's policy, if it has one.</param>
    /// <param name="maxStepRetries">The workflow's Max Step Retries.</param>
    /// <param name="stepRateLimits">The rate limits of the step, spent with the job's own.</param>
    internal static ScheduledJob CreateDispatchJob(ScheduledJob job, JobOccurrence occurrence, string jobData, WorkflowStepPolicy policy = null, int maxStepRetries = 0, IReadOnlyCollection<RateLimitUse> stepRateLimits = null) => new()
    {
        Id = job.Id,
        // Secret references in the job data are looked up in this project.
        ProjectId = occurrence.ProjectId,
        JobNameInWorker = job.JobNameInWorker,
        JobData = jobData,
        WorkerId = job.WorkerId,
        RoutingPattern = job.RoutingPattern,
        ZombieTimeoutMinutes = job.ZombieTimeoutMinutes,
        ExecutionTimeoutSeconds = policy?.TimeoutSeconds ?? job.ExecutionTimeoutSeconds,
        // With a policy, or with the workflow's Max Step Retries, the engine owns the retries: the worker's own would
        // multiply with them. Otherwise the job's own retries apply.
        MaxWorkerRetries = policy != null || maxStepRetries > 0 ? 0 : null,
        // The occurrence keeps its id in a retry, so this tells the dispatches apart.
        Attempt = occurrence.StepAttempt,
        Version = job.Version,
        DisplayName = job.DisplayName,
        CreatorUserName = "WorkflowEngine",
        // The publisher's gate spends them before the step goes to its worker; a full limit keeps the step queued.
        RateLimits = StepRateLimits(job.RateLimits, stepRateLimits),
    };

    /// <summary>
    /// The rate limits a step spends: its own, and those of its job that the step does not name. A step that names a
    /// limit of its job sets the key and units of that limit for itself, so the units are not spent twice.
    /// </summary>
    internal static List<RateLimitUse> StepRateLimits(IReadOnlyCollection<RateLimitUse> jobRateLimits, IReadOnlyCollection<RateLimitUse> stepRateLimits)
    {
        var uses = (stepRateLimits ?? []).Where(u => RateLimitRules.Normalize(u?.Name) != null).ToList();
        var named = uses.Select(u => RateLimitRules.Normalize(u.Name)).ToHashSet(StringComparer.Ordinal);

        uses.AddRange((jobRateLimits ?? []).Where(u => RateLimitRules.Normalize(u?.Name) is { } name && !named.Contains(name)));

        return uses;
    }
}
