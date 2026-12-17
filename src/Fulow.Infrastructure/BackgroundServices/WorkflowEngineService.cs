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

/// <summary>
/// Background service that orchestrates workflow (DAG) execution.
/// </summary>
/// <remarks>
/// Any number of instances may run. An instance claims runs that something happened to (<see cref="WorkflowRun.NextEvaluationAt"/>)
/// with <c>FOR UPDATE SKIP LOCKED</c>, works on them alone until it releases them or its claim expires, and publishes steps
/// only while it holds the claim. Events mark runs through <see cref="IWorkflowEngineSignal"/>; a sweep marks runs nobody
/// looked at for a while and runs whose claim expired, so a lost event or a stopped instance only delays a run.
/// <para>
/// Lock order. A pass locks, in its transaction: its runs, their step runs, the workflows whose runs it starts (advisory
/// locks), then the occurrences it writes; each kind in the order of the ids. Every other writer of several rows of one kind
/// (the signal, the sweep, the release, the status tracker) locks them in the order of their ids too and holds no row of a
/// kind that comes earlier in this list while it waits. Row locks are <c>FOR NO KEY UPDATE</c>, so the inserts of rows that
/// refer to them (logs, occurrences) do not wait for them.
/// </para>
/// </remarks>
public class WorkflowEngineService(IServiceProvider serviceProvider,
                                    IOptions<WorkflowEngineOptions> options,
                                    ILoggerFactory loggerFactory,
                                    IMemoryStatsRegistry memoryStatsRegistry = null) : MemoryTrackedBackgroundService(loggerFactory, options.Value, memoryStatsRegistry)
{
    private readonly IServiceProvider _serviceProvider = serviceProvider;
    private readonly IJobPublisher _rabbitMQPublisher = serviceProvider.GetRequiredService<IJobPublisher>();
    private readonly ISchedulerStore _redisScheduler = serviceProvider.GetRequiredService<ISchedulerStore>();
    private readonly IStatsStore _redisStatsService = serviceProvider.GetRequiredService<IStatsStore>();
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkflowEngineService>();
    private readonly WorkflowEngineOptions _options = options.Value;
    private readonly BackgroundServiceMetrics _metrics = serviceProvider.GetRequiredService<BackgroundServiceMetrics>();
    private readonly string _instanceId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly SemaphoreSlim _wake = new(0, 1);
    private DateTime _lastSweep = DateTime.MinValue;

    // Repairs of a step occurrence's binding or step status. Written without the Completed guard: the occurrences that
    // need them are usually Completed, and these columns are derived from the row's own final status.
    private static readonly List<string> _stepOccurrenceRepairProps = [nameof(JobOccurrence.WorkflowStepId), nameof(JobOccurrence.StepStatus)];
    private static readonly List<string> _workflowRunUpdateProps = [nameof(WorkflowRun.Status), nameof(WorkflowRun.StartTime), nameof(WorkflowRun.EndTime), nameof(WorkflowRun.DurationMs), nameof(WorkflowRun.Error), nameof(WorkflowRun.ConcurrencyKey), nameof(WorkflowRun.ConcurrencyGroup)];
    private static readonly List<string> _stepOccurrenceUpdateProps = [nameof(JobOccurrence.StepStatus), nameof(JobOccurrence.StepRetryCount), nameof(JobOccurrence.StepScheduledAt), nameof(JobOccurrence.RetryAfter), nameof(JobOccurrence.StepRetryAfterCount), nameof(JobOccurrence.Exception), nameof(JobOccurrence.Result), nameof(JobOccurrence.Status), nameof(JobOccurrence.EndTime), nameof(JobOccurrence.DurationMs), nameof(JobOccurrence.JobName), nameof(JobOccurrence.JobDisplayName)];
    private static readonly List<string> _stepOccurrenceDispatchProps = [nameof(JobOccurrence.Status), nameof(JobOccurrence.StepStatus), nameof(JobOccurrence.LastHeartbeat), nameof(JobOccurrence.EndTime), nameof(JobOccurrence.DurationMs), nameof(JobOccurrence.JobName), nameof(JobOccurrence.JobDisplayName), nameof(JobOccurrence.ZombieTimeoutMinutes), nameof(JobOccurrence.JobVersion), nameof(JobOccurrence.ExecutionTimeoutSeconds)];
    private static readonly List<string> _stepOccurrenceFailProps = [nameof(JobOccurrence.Status), nameof(JobOccurrence.StepStatus), nameof(JobOccurrence.Exception)];

    /// <inheritdoc/>
    protected override string ServiceName => "WorkflowEngine";

    /// <inheritdoc/>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.Debug("WorkflowEngine StartAsync called. Enabled={Enabled}", _options.Enabled);

        if (!_options.Enabled)
        {
            _logger.Warning("Workflow engine is disabled. Skipping startup.");
            return;
        }

        _logger.Information("Workflow engine service starting...");

        // Wait for database to be ready
        var databaseReady = false;

        for (int attempt = 1; attempt <= 30 && !databaseReady; attempt++)
        {
            try
            {
                await using var scope = _serviceProvider.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

                if (await dbContext.Database.CanConnectAsync(cancellationToken))
                {
                    _logger.Debug("Database connection ready on attempt {Attempt}", attempt);
                    databaseReady = true;
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Information("Database not ready yet (attempt {Attempt}/30): {Error}. Waiting 2s...", attempt, ex.Message);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }

        if (!databaseReady)
            _logger.Warning("Database was not reachable after 30 attempts. Workflow engine starts anyway and retries on each poll.");

        _logger.Debug("Calling base.StartAsync...");
        await base.StartAsync(cancellationToken);
        _logger.Information("Workflow engine service started successfully.");
    }

    /// <inheritdoc/>
    protected override async Task ExecuteWithMemoryTrackingAsync(CancellationToken stoppingToken)
    {
        _logger.Information("Workflow engine {InstanceId} started. Poll: {Interval}s, sweep: {Sweep}s", _instanceId, _options.PollingIntervalSeconds, _options.SweepIntervalSeconds);

        IAsyncDisposable subscription = null;

        try
        {
            subscription = await _serviceProvider.GetRequiredService<ISignalBus>().SubscribeAsync(IWorkflowEngineSignal.ChannelName, _ => Wake(), stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "Workflow engine could not listen for signals. It looks for work every {Interval}s.", _options.PollingIntervalSeconds);
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var processed = 0;

                using (_metrics.MeasureDuration(ServiceName))
                {
                    try
                    {
                        await CheckCronWorkflowsAsync(stoppingToken);

                        if (DateTime.UtcNow - _lastSweep >= TimeSpan.FromSeconds(Math.Max(1, _options.SweepIntervalSeconds)))
                        {
                            await SweepAsync(stoppingToken);
                            _lastSweep = DateTime.UtcNow;
                        }

                        processed = await ProcessWorkflowRunsAsync(stoppingToken);

                        _metrics.RecordServiceIteration(ServiceName);
                    }
                    catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        _metrics.RecordServiceError(ServiceName, ex.GetType().Name);
                        _logger.Error(ex, "Error during workflow engine iteration");
                    }
                    finally
                    {
                        TrackMemoryAfterIteration();
                    }
                }

                // A full batch means there is more to do.
                if (processed >= Math.Max(1, _options.BatchSize))
                    continue;

                try
                {
                    await _wake.WaitAsync(TimeSpan.FromSeconds(Math.Max(1, _options.PollingIntervalSeconds)), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
        finally
        {
            if (subscription != null)
                await subscription.DisposeAsync();
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already awake.
        }
    }

    /// <summary>
    /// Marks the runs that nobody looked at for a sweep interval, and the runs of instances whose claim expired.
    /// </summary>
    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var now = DateTime.UtcNow;
        var staleBefore = now.AddSeconds(-Math.Max(1, _options.SweepIntervalSeconds));

        // Rows are locked in the order of their ids, like every writer of several runs.
        var marked = await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
            FROM (SELECT "Id" FROM "WorkflowRuns"
                  WHERE "Status" IN (0, 1) AND "NextEvaluationAt" IS NULL
                    AND ("Status" = 1 OR "ScheduledAt" IS NULL OR "ScheduledAt" <= {now})
                    AND (("ClaimExpiresAt" IS NOT NULL AND "ClaimExpiresAt" < {now}) OR ("ClaimedBy" IS NULL AND ("EvaluatedAt" IS NULL OR "EvaluatedAt" < {staleBefore})))
                  ORDER BY "Id"
                  FOR NO KEY UPDATE) due
            WHERE r."Id" = due."Id"
            """, cancellationToken);

        if (marked > 0)
            _logger.Debug("Workflow engine sweep marked {Count} runs", marked);
    }

    /// <summary>
    /// Claims runs that wait for the engine. A run another instance holds is skipped, not waited for.
    /// </summary>
    private async Task<List<Guid>> ClaimRunsAsync(FulowDbContext dbContext, DateTime now, CancellationToken cancellationToken)
    {
        var expires = now.AddSeconds(Math.Max(5, _options.ClaimSeconds));
        var batch = Math.Max(1, _options.BatchSize);

        return await dbContext.Database.SqlQuery<Guid>($"""
            UPDATE "WorkflowRuns" r SET "ClaimedBy" = {_instanceId}, "ClaimExpiresAt" = {expires}, "NextEvaluationAt" = NULL
            FROM (SELECT "Id" FROM "WorkflowRuns"
                  WHERE "NextEvaluationAt" <= {now} AND "Status" IN (0, 1) AND ("ClaimExpiresAt" IS NULL OR "ClaimExpiresAt" < {now})
                  ORDER BY "NextEvaluationAt"
                  LIMIT {batch}
                  FOR UPDATE SKIP LOCKED) due
            WHERE r."Id" = due."Id"
            RETURNING r."Id" AS "Value"
            """).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Gives claimed runs back, with when they are due again. A run whose claim this instance lost is left alone.
    /// </summary>
    private async Task ReleaseRunsAsync(FulowDbContext dbContext, Dictionary<Guid, DateTime?> wakes, List<Guid> finishedWorkflowIds, CancellationToken cancellationToken, List<Guid> endedRunIds = null)
    {
        var now = DateTime.UtcNow;

        if (wakes.Count > 0)
        {
            var ids = wakes.Keys.ToArray();
            var times = wakes.Values.ToArray();

            // An event that came while the run was claimed set NextEvaluationAt again; it is kept unless the run is due earlier.
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r
                SET "ClaimedBy" = NULL, "ClaimExpiresAt" = NULL, "EvaluatedAt" = {now},
                    "NextEvaluationAt" = CASE WHEN r."Status" NOT IN (0, 1) THEN NULL WHEN r."NextEvaluationAt" IS NULL THEN w.wake WHEN w.wake IS NULL THEN r."NextEvaluationAt" ELSE LEAST(r."NextEvaluationAt", w.wake) END
                FROM (SELECT l."Id" AS id, u.wake
                      FROM "WorkflowRuns" l JOIN unnest({ids}, {times}) AS u(id, wake) ON l."Id" = u.id
                      WHERE l."ClaimedBy" = {_instanceId}
                      ORDER BY l."Id"
                      FOR NO KEY UPDATE OF l) w
                WHERE r."Id" = w.id AND r."ClaimedBy" = {_instanceId}
                """, cancellationToken);
        }

        // Runs started by steps of runs that ended: they are cancelled.
        var ended = (endedRunIds ?? []).Distinct().Select(id => (Guid?)id).ToArray();

        if (ended.Length > 0)
        {
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
                FROM (SELECT "Id" FROM "WorkflowRuns" WHERE "ParentRunId" = ANY({ended}) AND "Status" IN (0, 1) ORDER BY "Id" FOR NO KEY UPDATE) c
                WHERE r."Id" = c."Id"
                """, cancellationToken);
        }

        // Runs that wait for another run of their workflow to finish (overlap policy Queue).
        var workflowIds = finishedWorkflowIds.Distinct().ToArray();

        if (workflowIds.Length > 0)
        {
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
                FROM (SELECT "Id" FROM "WorkflowRuns"
                      WHERE "WorkflowId" = ANY({workflowIds}) AND "Status" = 0 AND "NextEvaluationAt" IS NULL AND ("ScheduledAt" IS NULL OR "ScheduledAt" <= {now})
                      ORDER BY "Id"
                      FOR NO KEY UPDATE) q
                WHERE r."Id" = q."Id"
                """, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.Information("Workflow engine service stopping...");

        await base.StopAsync(cancellationToken);

        _logger.Information("Workflow engine service stopped.");
    }

    /// <summary>
    /// Checks all active workflows with a cron expression and triggers a run if the schedule is due.
    /// </summary>
    private async Task CheckCronWorkflowsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var projectContext = scope.ServiceProvider.GetRequiredService<IProjectContext>();

        var now = DateTime.UtcNow;

        var cronWorkflows = await dbContext.Workflows.AsNoTracking()
                                                     .Where(w => w.IsActive && w.CronExpression != null)
                                                     // The schedules of archived projects are paused.
                                                     .Where(w => !dbContext.Projects.Any(p => p.Id == w.ProjectId && p.ArchivedAt != null))
                                                     .Select(Workflow.Projections.CheckCron)
                                                     .ToListAsync(cancellationToken);

        foreach (var workflow in cronWorkflows)
        {
            try
            {
                var cronExpr = CronExpression.Parse(workflow.CronExpression, CronFormat.IncludeSeconds);

                // Use last scheduled run time as the base; fall back to slightly before now to catch first-ever runs
                var fromTime = workflow.LastScheduledRunAt ?? now.AddSeconds(-_options.PollingIntervalSeconds * 2);

                var zone = ZonedCron.ResolveTimeZone(workflow.TimeZoneId);
                var nextOccurrence = ZonedCron.GetNextOccurrence(cronExpr, fromTime, zone);

                if (nextOccurrence.HasValue && nextOccurrence.Value <= now)
                {
                    // The slot, not the clock: recording "now" shifts the base of the next calculation on short periods.
                    // The newest elapsed slot, so that catching up after downtime fires once rather than slot by slot.
                    var slot = ZonedCron.GetOccurrences(cronExpr, nextOccurrence.Value, now, zone).Last();

                    // Claim the slot before triggering. If recording the slot failed after the trigger, every later pass
                    // would see the old base and trigger again; claimed first, a failed trigger misses one slot instead.
                    var claimed = await dbContext.Workflows.Where(w => w.Id == workflow.Id && (w.LastScheduledRunAt == null || w.LastScheduledRunAt < slot))
                                                           .ExecuteUpdateAsync(s => s.SetProperty(w => w.LastScheduledRunAt, (DateTime?)slot), cancellationToken);

                    if (claimed == 0)
                        continue;

                    var command = new TriggerWorkflowCommand
                    {
                        WorkflowId = workflow.Id,
                        Reason = "Cron schedule",
                        FromSchedule = true,
                        Input = workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput),
                        ShouldLogActivity = false,
                    };

                    // The trigger handler is a request handler: run it in the workflow's project so the run lands there.
                    using (projectContext.EnterProjectScope(workflow.ProjectId))
                    {
                        var response = await mediator.Send(command, cancellationToken);

                        if (!response.IsSuccess)
                        {
                            _logger.Error("Workflow {WorkflowId} could not be triggered by its schedule: {Error}", workflow.Id, response.Messages?.FirstOrDefault()?.Message);
                            continue;
                        }
                    }

                    _logger.Debug("Workflow {WorkflowId} triggered by cron schedule ({CronExpression})", workflow.Id, workflow.CronExpression);
                }
            }
            catch (Exception ex)
            {
                _metrics.RecordServiceError(ServiceName, "Cron_Schedule_Check_Failed");
                _logger.Error(ex, "Error checking cron schedule for workflow {WorkflowId}", workflow.Id);
            }
        }
    }

    /// <summary>
    /// Processes all active workflow runs.
    /// </summary>
    private async Task<int> ProcessWorkflowRunsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var now = DateTime.UtcNow;

        var claimed = await ClaimRunsAsync(dbContext, now, cancellationToken);

        if (claimed.Count == 0)
            return 0;

        var activeRuns = await dbContext.WorkflowRuns.AsNoTracking()
                                        .AsSplitQuery()
                                        .Include(r => r.StepOccurrences)
                                        .Include(r => r.StepRuns)
                                        .Include(r => r.Workflow)
                                        .Where(r => claimed.Contains(r.Id))
                                        .ToListAsync(cancellationToken);

        // Large outputs are in the payload store; the pass works with them as if they were in their step runs.
        var payloadStore = scope.ServiceProvider.GetService<IWorkflowPayloadStore>();
        var payloads = await LoadPayloadsAsync(payloadStore, activeRuns, cancellationToken);

        var wakes = claimed.ToDictionary(id => id, _ => (DateTime?)null);
        var finishedWorkflowIds = new List<Guid>();
        var endedRunIds = new List<Guid>();
        var processed = false;

        try
        {
            await ProcessClaimedRunsAsync(scope, dbContext, activeRuns, now, wakes, finishedWorkflowIds, endedRunIds, new PayloadAccess(payloadStore, payloads), cancellationToken);
            processed = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error(ex, "Error processing {Count} workflow runs. They are looked at again.", claimed.Count);

            foreach (var id in claimed)
                wakes[id] = DateTime.UtcNow.AddSeconds(Math.Max(1, _options.PollingIntervalSeconds));
        }
        finally
        {
            await ReleaseRunsAsync(dbContext, wakes, finishedWorkflowIds, CancellationToken.None, endedRunIds);
        }

        // Flow triggers that watch the workflows of the runs that ended start their runs.
        if (processed && endedRunIds.Count > 0 && _serviceProvider.GetService<IFlowTriggerDispatcher>() is { } flowTriggers)
            await flowTriggers.RunsEndedAsync(endedRunIds, CancellationToken.None);

        // The background agent looks at the ones that failed.
        if (processed && endedRunIds.Count > 0)
            _serviceProvider.GetService<Fulow.Application.Features.Ai.Agent.BackgroundAgentEvents>()?.RunsEnded(endedRunIds);

        return claimed.Count;
    }

    /// <summary>
    /// Works on claimed runs: decides what each can do, writes it in one transaction while the claims are held, and
    /// publishes the steps after the commit.
    /// </summary>
    private async Task ProcessClaimedRunsAsync(AsyncServiceScope scope,
                                               FulowDbContext dbContext,
                                               List<WorkflowRun> activeRuns,
                                               DateTime now,
                                               Dictionary<Guid, DateTime?> wakes,
                                               List<Guid> finishedWorkflowIds,
                                               List<Guid> endedRunIds,
                                               PayloadAccess payloads,
                                               CancellationToken cancellationToken)
    {
        if (activeRuns.Count == 0)
            return;

        _logger.Debug("Processing {Count} workflow runs", activeRuns.Count);

        // What each execution counts as on the dashboard before this pass. It is counted once, when it is first
        // dispatched; a rerun moves it from its outcome back to Queued instead of counting it again.
        var countedBefore = activeRuns.SelectMany(r => r.StepOccurrences)
                                      .DistinctBy(o => o.Id)
                                      .ToDictionary(o => o.Id, o => new CountedStatus(o.Status, o.StepRetryCount + o.StepRetryAfterCount > 0));

        // The overlap policy counts the active runs of the workflows, not only the claimed ones.
        var workflowIds = activeRuns.Select(r => r.WorkflowId).Distinct().ToList();
        var claimedIds = activeRuns.Select(r => r.Id).ToList();

        // Keyed workflows need the input of runs that have not started yet to know their key.
        var keyedWorkflows = activeRuns.Where(r => !string.IsNullOrWhiteSpace(r.Workflow?.ConcurrencyKey)).Select(r => r.WorkflowId).Distinct().ToList();

        var otherRuns = await dbContext.WorkflowRuns.AsNoTracking()
                                       .Where(r => workflowIds.Contains(r.WorkflowId) && !claimedIds.Contains(r.Id)
                                                   && (r.Status == WorkflowStatus.Running || (r.Status == WorkflowStatus.Pending && (r.ScheduledAt == null || r.ScheduledAt <= now))))
                                       .Select(r => new WorkflowRun
                                       {
                                           Id = r.Id,
                                           ProjectId = r.ProjectId,
                                           WorkflowId = r.WorkflowId,
                                           Status = r.Status,
                                           ScheduledAt = r.ScheduledAt,
                                           CreatedAt = r.CreatedAt,
                                           StartTime = r.StartTime,
                                           ConcurrencyKey = r.ConcurrencyKey,
                                           ConcurrencyGroup = r.ConcurrencyGroup,
                                           Input = r.Status == WorkflowStatus.Pending && r.ConcurrencyKey == null && keyedWorkflows.Contains(r.WorkflowId) ? r.Input : null,
                                       })
                                       .ToListAsync(cancellationToken);

        // The workflow of each run, so the key and the group of runs claimed elsewhere are known too.
        var workflowsById = activeRuns.Where(r => r.Workflow != null).GroupBy(r => r.WorkflowId).ToDictionary(g => g.Key, g => g.First().Workflow);

        foreach (var other in otherRuns)
            other.Workflow = workflowsById.GetValueOrDefault(other.WorkflowId);

        // A run takes its key and group when it starts; until then they are worked out from its input.
        foreach (var run in activeRuns.Where(r => r.Status == WorkflowStatus.Pending && r.Workflow != null))
        {
            run.ConcurrencyKey ??= WorkflowOverlap.KeyOf(run);
            run.ConcurrencyGroup ??= WorkflowOverlap.GroupOf(run);
        }

        var (groupLimits, groupActiveElsewhere) = await LoadConcurrencyGroupsAsync(dbContext, activeRuns.Concat(otherRuns), cancellationToken);

        // Process all runs in memory — collect all changes without touching the DB
        var runsToUpdate = new List<WorkflowRun>();
        var occurrencesToUpdate = new List<JobOccurrence>();
        var pendingDispatches = new List<(WorkflowRun Run, JobOccurrence Occurrence, WorkflowStepDefinition StepDef)>();
        var runningOccurrencesToCancel = new List<JobOccurrence>();
        var repairedOccurrences = new List<JobOccurrence>();

        var overlap = WorkflowOverlap.Decide(activeRuns.Concat(otherRuns), groupLimits, groupActiveElsewhere);
        var (waitingRuns, skippedRuns) = overlap;

        // CancelInProgress: older runs of the same key make room. Runs of this pass are cancelled in it; runs claimed
        // elsewhere through the cancel command, after the pass.
        var claimed = activeRuns.Select(r => r.Id).ToHashSet();
        var keyCancellations = overlap.CancelRunning.Where(id => !claimed.Contains(id)).ToList();
        var passes = new Dictionary<Guid, RunPass>();

        // A run started by a step ends with the run of that step.
        var parentIds = activeRuns.Where(r => r.ParentRunId != null).Select(r => r.ParentRunId.Value).Distinct().ToList();
        var parentStatuses = parentIds.Count > 0
            ? await dbContext.WorkflowRuns.AsNoTracking().Where(r => parentIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Status, cancellationToken)
            : [];

        // Values of the key/value store that kv() in the expressions of these runs reads.
        var kvValues = await Services.KeyValue.WorkflowKvSupport.LoadAsync(scope.ServiceProvider, activeRuns.Select(r => (r.ProjectId, (IEnumerable<WorkflowStepDefinition>)ResolveRunDefinition(r).Steps.Values)), cancellationToken);

        foreach (var run in activeRuns)
        {
            if (run.ParentRunId is Guid parentId && (!parentStatuses.TryGetValue(parentId, out var parentStatus) || parentStatus is not (WorkflowStatus.Pending or WorkflowStatus.Running)))
            {
                CancelRun(run, now, "The run that started it has ended.", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
                continue;
            }

            // Waits for another run of the workflow to finish.
            if (waitingRuns.Contains(run.Id))
                continue;

            if (overlap.CancelRunning.Contains(run.Id))
            {
                CancelRun(run, now, "Cancelled: a newer run with the same concurrency key started (policy CancelInProgress).", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
                continue;
            }

            if (skippedRuns.Contains(run.Id))
            {
                CancelRun(run, now, $"Skipped: {WorkflowOverlap.GetLimit(run.Workflow)} run(s) of the workflow were still active.", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
                continue;
            }

            var marks = (Runs: runsToUpdate.Count, Occurrences: occurrencesToUpdate.Count, Dispatches: pendingDispatches.Count, Cancels: runningOccurrencesToCancel.Count);

            try
            {
                using (Services.KeyValue.WorkflowKvSupport.Use(kvValues, run.ProjectId))
                    passes[run.Id] = DetectRunChanges(run, now, runsToUpdate, occurrencesToUpdate, pendingDispatches, runningOccurrencesToCancel, repairedOccurrences);
            }
            catch (Exception ex)
            {
                _metrics.RecordServiceError(ServiceName, "Workflow_Run_Processing_Failed");
                _logger.Error(ex, "Error processing workflow run {RunId}. The run is failed.", run.Id);

                // Processing a run is in memory only, so the same error would come back on every pass and the run would
                // stay Running for ever. Drop what this run queued so far and fail it instead.
                runsToUpdate.RemoveRange(marks.Runs, runsToUpdate.Count - marks.Runs);
                occurrencesToUpdate.RemoveRange(marks.Occurrences, occurrencesToUpdate.Count - marks.Occurrences);
                pendingDispatches.RemoveRange(marks.Dispatches, pendingDispatches.Count - marks.Dispatches);
                runningOccurrencesToCancel.RemoveRange(marks.Cancels, runningOccurrencesToCancel.Count - marks.Cancels);

                try
                {
                    FailRun(run, now, $"The workflow engine could not process this run: {ex.Message}", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
                }
                catch (Exception failEx)
                {
                    _logger.Error(failEx, "Could not fail workflow run {RunId}", run.Id);
                }
            }
        }

        runsToUpdate = [.. runsToUpdate.Distinct()];

        // KV nodes that start in this pass run now and are recorded with their outcome.
        var kvRuns = await ExecuteKvNodesAsync(scope, activeRuns, passes, now, cancellationToken);
        occurrencesToUpdate = [.. occurrencesToUpdate.Distinct()];

        // Load all jobs needed for dispatch and for naming non-dispatched occurrences (skipped, cancelled, delayed)
        var jobIds = pendingDispatches.Where(d => d.StepDef.JobId.HasValue)
                                      .Select(d => d.StepDef.JobId!.Value)
                                      .Concat(occurrencesToUpdate.Where(o => string.IsNullOrWhiteSpace(o.JobName) && o.WorkflowStepId.HasValue && o.JobId != Guid.Empty)
                                                                 .Select(o => o.JobId))
                                      .Distinct()
                                      .ToList();

        var jobsById = jobIds.Count > 0 ? await dbContext.ScheduledJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, cancellationToken) : [];

        // Populate the names for occurrences that were never dispatched (skipped, cancelled, delayed) of runs created
        // before occurrences were named when the run was created
        foreach (var occ in occurrencesToUpdate.Where(o => string.IsNullOrWhiteSpace(o.JobName) && o.WorkflowStepId.HasValue))
        {
            if (jobsById.TryGetValue(occ.JobId, out var nameJob))
            {
                occ.JobName = nameJob.JobNameInWorker;
                occ.JobDisplayName ??= nameJob.DisplayName;
            }
        }

        // Resolve job data for each dispatch; mark as failed if job not found
        var validDispatches = new List<StepDispatch>();

        foreach (var (run, occurrence, stepDef) in pendingDispatches)
        {
            if (stepDef.NodeType != WorkflowNodeType.Task || !stepDef.JobId.HasValue)
                continue;

            if (!jobsById.TryGetValue(stepDef.JobId.Value, out var job))
            {
                FailBeforeDispatch(occurrence, $"Job {stepDef.JobId} not found.");
                continue;
            }

            // An inline step runs the worker, job type and data of the run's version, not what its job holds now.
            job = WorkflowInlineTasks.ForDispatch(job, stepDef);

            // Merge priority (lowest to highest):
            // 1. job.JobData (design-time base)
            // 2. stepDef.Input (per-step, with expressions)
            // 3. run.StepJobData[stepId] (run-time per-step data)
            string jobData;

            try
            {
                using (Services.KeyValue.WorkflowKvSupport.Use(kvValues, run.ProjectId))
                    jobData = BuildStepData(job.JobData, stepDef, run, now);

                if (run.StepJobData != null && run.StepJobData.TryGetValue(stepDef.Id, out var runtimeStepData))
                    jobData = JobDataOverride.Merge(jobData, runtimeStepData, "job data of this run");
            }
            // InvalidOperationException: text in the data that is not valid Unicode.
            catch (Exception ex) when (ex is FormatException or InvalidOperationException)
            {
                occurrence.JobName ??= job.JobNameInWorker;
                FailBeforeDispatch(occurrence, ex.Message);
                continue;
            }

            validDispatches.Add(new StepDispatch(run, occurrence, stepDef, job, jobData));
        }

        // The failure strategy handles the step on the next pass, like any other failed step.
        void FailBeforeDispatch(JobOccurrence occurrence, string error)
        {
            occurrence.StepStatus = WorkflowStepStatus.Failed;
            occurrence.Status = JobOccurrenceStatus.Failed;
            occurrence.EndTime = now;
            occurrence.Exception = error;

            // A retried step is already in the list.
            if (!occurrencesToUpdate.Contains(occurrence))
                occurrencesToUpdate.Add(occurrence);
        }

        // A run cancelled (or otherwise finished) while this pass worked on it keeps that outcome: nothing of it is written
        // or dispatched.
        var activeRunIds = activeRuns.Select(r => r.Id).ToList();
        var finishedRunIds = (await dbContext.WorkflowRuns.AsNoTracking()
                                             .Where(r => activeRunIds.Contains(r.Id) && r.Status != WorkflowStatus.Pending && r.Status != WorkflowStatus.Running)
                                             .Select(r => r.Id)
                                             .ToListAsync(cancellationToken)).ToHashSet();

        if (finishedRunIds.Count > 0)
        {
            runsToUpdate.RemoveAll(r => finishedRunIds.Contains(r.Id));
            occurrencesToUpdate.RemoveAll(o => o.WorkflowRunId is Guid runId && finishedRunIds.Contains(runId));
            validDispatches.RemoveAll(d => finishedRunIds.Contains(d.Run.Id));
            runningOccurrencesToCancel.RemoveAll(o => o.WorkflowRunId is Guid runId && finishedRunIds.Contains(runId));
        }

        // Runs, steps and logs of the pass in one transaction. Otherwise a run could be seen - or, when the engine stops in
        // between, stay - Failed while its steps are still Pending. Nothing is published before it is committed.
        var dispatches = new List<StepDispatch>();
        var stepRunChanges = new List<WorkflowStepRun>();

        // A deadline is missed once, whatever becomes of the run.
        var overdueRuns = activeRuns.Where(r => !finishedRunIds.Contains(r.Id) && !skippedRuns.Contains(r.Id) && WorkflowOverlap.HasMissedDeadline(r, now)).ToList();
        var overdueRunIds = overdueRuns.ConvertAll(r => r.Id);
        // Runs that SubWorkflow and ForEach steps start in this pass.
        var childRuns = await CreateChildRunsAsync(dbContext, activeRuns, passes, now, cancellationToken);
        var parentsToWake = new List<Guid>();

        HashSet<Guid> notOwned = [];
        HashSet<Guid> racedRunIds = [];
        HashSet<Guid> gated = [];

        void DropRuns(HashSet<Guid> runIds)
        {
            if (runIds.Count == 0)
                return;

            runsToUpdate.RemoveAll(r => runIds.Contains(r.Id));
            occurrencesToUpdate.RemoveAll(o => o.WorkflowRunId is Guid runId && runIds.Contains(runId));
            repairedOccurrences.RemoveAll(o => o.WorkflowRunId is Guid runId && runIds.Contains(runId));
            validDispatches.RemoveAll(d => runIds.Contains(d.Run.Id));
            runningOccurrencesToCancel.RemoveAll(o => o.WorkflowRunId is Guid runId && runIds.Contains(runId));
            overdueRuns.RemoveAll(r => runIds.Contains(r.Id));
            overdueRunIds.RemoveAll(runIds.Contains);
        }


        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            // The claims fence the writes: a run whose claim expired and was taken by another instance is not written here.
            notOwned = await GetLostClaimsAsync(dbContext, activeRuns, ct);
            DropRuns(notOwned);

            // A step run changed by someone else since it was read (an event or an answer that came during the pass) means
            // this pass decided on old data: the run is looked at again instead.
            racedRunIds = await GetChangedStepRunsAsync(dbContext, activeRuns.Where(r => !notOwned.Contains(r.Id)).ToList(), ct);
            notOwned.UnionWith(racedRunIds);
            DropRuns(racedRunIds);

            // Two instances could each start a run of a workflow that allows one: the starts are counted again here.
            gated = await GateStartsAsync(dbContext, activeRuns.Where(r => !notOwned.Contains(r.Id)), passes, ct);
            DropRuns(gated);

            await dbContext.LockOccurrencesAsync(repairedOccurrences.Concat(occurrencesToUpdate).Concat(validDispatches.Select(d => d.Occurrence)).Select(o => o.Id), ct);

            // Repairs first: the guarded update below writes the same in-memory rows and must not be undone by them.
            if (repairedOccurrences.Count > 0)
                await dbContext.BulkUpdateAsync(repairedOccurrences.Distinct().ToList(), bc => bc.PropertiesToInclude = bc.PropertiesToIncludeOnUpdate = _stepOccurrenceRepairProps, cancellationToken: ct);

            if (runsToUpdate.Count > 0)
                await dbContext.BulkUpdateAsync(runsToUpdate, bc => bc.PropertiesToInclude = bc.PropertiesToIncludeOnUpdate = _workflowRunUpdateProps, cancellationToken: ct);

            if (occurrencesToUpdate.Count > 0)
                await dbContext.BulkUpdateGuardedAsync(occurrencesToUpdate, static (_, row) => IsStepRowWritable(row), bc => bc.PropertiesToInclude = bc.PropertiesToIncludeOnUpdate = _stepOccurrenceUpdateProps, ct);

            if (overdueRuns.Count > 0)
                await dbContext.WorkflowRuns.Where(r => overdueRunIds.Contains(r.Id)).ExecuteUpdateAsync(s => s.SetProperty(r => r.DeadlineAlertedAt, (DateTime?)now), ct);

            dispatches = validDispatches.Count > 0 ? await SaveDispatchesAsync(dbContext, validDispatches, ct) : [];

            bool Starts(Guid runId) => !notOwned.Contains(runId) && !gated.Contains(runId) && !finishedRunIds.Contains(runId);

            var started = childRuns.Runs.Where(c => Starts(c.ParentRunId.Value)).ToList();
            var iterations = childRuns.Iterations.Where(i => Starts(i.RunId)).ToList();

            foreach (var iteration in iterations)
                await OffloadAsync(iteration, payloads, ct);

            if (started.Count > 0 || iterations.Count > 0)
            {
                dbContext.WorkflowRuns.AddRange(started);
                dbContext.WorkflowStepRuns.AddRange(iterations);
                await dbContext.SaveChangesAsync(ct);
                dbContext.ChangeTracker.Clear();
            }

            stepRunChanges = await SaveStepRunsAsync(dbContext, activeRuns.Where(r => !notOwned.Contains(r.Id) && !gated.Contains(r.Id) && !finishedRunIds.Contains(r.Id)), passes, payloads, ct);

            // Child runs that ended give their outcome to the step that started them.
            parentsToWake = await CompleteParentStepsAsync(dbContext, runsToUpdate, passes, payloads, now, ct);

            await transaction.CommitAsync(ct);
        }, cancellationToken);

        // Fast path: the services of agents and knowledge nodes go on with what this pass left them now, not at their next poll.
        if (_serviceProvider.GetService<WorkflowNodeWake>() is { } nodeWake)
        {
            foreach (var nodeType in stepRunChanges.Where(c => c.WakeAt != null && c.Status == WorkflowStepStatus.Running).Select(c => c.NodeType).Distinct())
                nodeWake.Notify(nodeType);
        }

        foreach (var run in activeRuns)
        {
            if (racedRunIds.Contains(run.Id))
            {
                wakes[run.Id] = now;
                continue;
            }

            if (notOwned.Contains(run.Id))
            {
                wakes.Remove(run.Id);
                continue;
            }

            // A run that may not start yet is woken when another run of its workflow finishes.
            if (gated.Contains(run.Id) || finishedRunIds.Contains(run.Id))
                continue;

            wakes[run.Id] = stepRunChanges.Exists(s => s.RunId == run.Id && s.Status == WorkflowStepStatus.Failed && s.OccurrenceId == null) || kvRuns.Contains(run.Id)
                ? now
                : GetWake(run, passes.GetValueOrDefault(run.Id), now, runsToUpdate, occurrencesToUpdate, dispatches);

            if (run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
            {
                finishedWorkflowIds.Add(run.WorkflowId);
                endedRunIds.Add(run.Id);
            }
        }

        // An item of a ForEach that could not start may have been its last.
        foreach (var runId in childRuns.WakeNow.Where(id => wakes.ContainsKey(id) && !notOwned.Contains(id)))
            wakes[runId] = now;

        // The runs whose steps the ended child runs were.
        if (parentsToWake.Count > 0)
            await scope.ServiceProvider.GetRequiredService<IWorkflowEngineSignal>().RunsChangedAsync(parentsToWake, CancellationToken.None);

        if (childRuns.Runs.Count > 0)
            await scope.ServiceProvider.GetRequiredService<IWorkflowEngineSignal>().WakeAsync(CancellationToken.None);

        foreach (var run in overdueRuns)
            SendDeadlineAlert(scope.ServiceProvider.GetService<IAlertNotifier>(), run);

        var eventPublisher = scope.ServiceProvider.GetService<IJobOccurrenceEventPublisher>();

        // Steps retried after a delay are Queued again now; those dispatched in this pass are counted below.
        var dispatchedIds = dispatches.Select(d => d.Occurrence.Id).ToHashSet();

        MoveCounters(occurrencesToUpdate.Where(o => !dispatchedIds.Contains(o.Id) && o.Status == JobOccurrenceStatus.Queued
                                                    && countedBefore.TryGetValue(o.Id, out var before) && before.Status != JobOccurrenceStatus.Queued)
                                        .Select(o => (countedBefore[o.Id].Status, JobOccurrenceStatus.Queued))
                                        .ToList());

        if (dispatches.Count > 0)
        {
            // Handled on the next pass of the run, like any other failed step.
            foreach (var failed in await PublishStepsAsync(dbContext, eventPublisher, dispatches, countedBefore, cancellationToken))
                wakes[failed.WorkflowRunId!.Value] = DateTime.UtcNow;
        }

        // Approvals that started to wait in this pass are announced.
        var startedApprovals = stepRunChanges.Where(s => s.NodeType == WorkflowNodeType.Approval && s.Status == WorkflowStepStatus.Running && passes.GetValueOrDefault(s.RunId)?.WaitKeys.ContainsKey(s.StepId) == true).ToList();

        if (startedApprovals.Count > 0)
            await scope.ServiceProvider.GetRequiredService<WorkflowApprovalNotifier>().NotifyAsync(startedApprovals, cancellationToken);

        if (eventPublisher != null && (stepRunChanges.Count > 0 || runsToUpdate.Count > 0))
            await PublishRunUpdatesAsync(eventPublisher, activeRuns, runsToUpdate, stepRunChanges, cancellationToken);

        // Send Redis cancellation signals for Running steps that were cancelled due to workflow failure/timeout
        if (runningOccurrencesToCancel.Count > 0)
        {
            var cancellationService = scope.ServiceProvider.GetService<IJobCancellationService>();

            if (cancellationService != null)
            {
                foreach (var occ in runningOccurrencesToCancel)
                {
                    try
                    {
                        await cancellationService.PublishCancellationAsync(occ.Id, occ.JobId, occ.Id, "Workflow stopped", cancellationToken);
                        await _redisScheduler.MarkJobAsCompletedAsync(occ.JobId, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.Warning(ex, "Failed to send cancellation signal for workflow step occurrence {OccurrenceId}", occ.Id);
                    }
                }
            }
        }

        // CancelInProgress for runs another engine instance holds: the cancel command stops them the way a user would.
        if (keyCancellations.Count > 0)
        {
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            foreach (var runId in keyCancellations)
            {
                try
                {
                    await mediator.Send(new Application.Features.Workflows.CancelWorkflow.CancelWorkflowCommand
                    {
                        WorkflowRunId = runId,
                        Reason = "Cancelled: a newer run with the same concurrency key started (policy CancelInProgress).",
                    }, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.Warning(ex, "Failed to cancel workflow run {RunId} for CancelInProgress", runId);
                }
            }
        }
    }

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

    /// <summary>
    /// Processes a single workflow run in memory: mutates run/step state and populates change lists.
    /// No database calls — all persistence is batched at the caller level.
    /// </summary>
    private RunPass DetectRunChanges(WorkflowRun run,
                                  DateTime now,
                                  List<WorkflowRun> runsToUpdate,
                                  List<JobOccurrence> occurrencesToUpdate,
                                  List<(WorkflowRun Run, JobOccurrence Occurrence, WorkflowStepDefinition StepDef)> pendingDispatches,
                                  List<JobOccurrence> runningOccurrencesToCancel,
                                  List<JobOccurrence> repairedOccurrences)
    {
        // What this run changes in this pass; nothing at all means it cannot move any more (see the end).
        var occurrenceChangesBefore = occurrencesToUpdate.Count;
        var dispatchesBefore = pendingDispatches.Count;

        // Start pending run
        var started = run.Status == WorkflowStatus.Pending;

        if (started)
        {
            run.Status = WorkflowStatus.Running;
            run.StartTime = now;
            runsToUpdate.Add(run);
        }

        // Check for timeout
        if (run.Workflow?.TimeoutSeconds > 0 && run.StartTime.HasValue && (now - run.StartTime.Value).TotalSeconds > run.Workflow.TimeoutSeconds)
        {
            CancelRun(run, now, "Workflow timed out", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
            return RunPass.Done;
        }

        var (stepDefinitions, workflowEdges) = ResolveRunDefinition(run);

        if (!BindStepOccurrences(run, stepDefinitions, repairedOccurrences, out var bindingError))
        {
            FailRun(run, now, bindingError, runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
            return RunPass.Done;
        }

        ReconcileStepStatuses(run, repairedOccurrences);

        // Committed as dispatched by an instance that stopped before it published them.
        var unpublished = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Running && o.Status == JobOccurrenceStatus.Queued
                                                         && run.StepRuns.Exists(r => r.OccurrenceId == o.Id && r.Iteration == 0 && r.PublishedAt == null && r.Attempt == o.StepAttempt)).ToList();

        // A step whose job asked to be run again at a given time (retry-after) waits for that time instead of
        // failing, until the workflow's MaxRetryAfter is used up. These reruns don't count against MaxStepRetries.
        var maxRetryAfter = run.Workflow?.MaxRetryAfter ?? 0;

        foreach (var occ in run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Failed && o.RetryAfter != null))
        {
            if (occ.StepRetryAfterCount < maxRetryAfter)
            {
                occ.StepStatus = WorkflowStepStatus.Delayed;
                occ.StepScheduledAt = occ.RetryAfter;
                occ.StepRetryAfterCount++;

                _logger.Debug("Step occurrence {OccurrenceId} of run {RunId} will be rerun at {RetryAfter} ({Count}/{Max})", occ.Id, run.Id, occ.RetryAfter, occ.StepRetryAfterCount, maxRetryAfter);
            }
            else
            {
                occ.Exception = $"{occ.Exception}{Environment.NewLine}Retry-after limit reached ({maxRetryAfter}); the failure is handled normally.";
            }

            occ.RetryAfter = null;
            occurrencesToUpdate.Add(occ);
        }

        // Check for failures
        var failureStrategy = run.Workflow?.FailureStrategy ?? WorkflowFailureStrategy.StopOnFirstFailure;

        foreach (var occ in run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Failed).ToList())
        {
            var policy = stepDefinitions.GetValueOrDefault(occ.WorkflowStepId!.Value)?.Policy;

            if (!WorkflowStepRetry.ShouldRetry(policy, run.Workflow?.MaxStepRetries ?? 0, occ.StepRetryCount, occ.Status, occ.Exception))
                continue;

            var backoff = WorkflowStepRetry.GetBackoff(policy, occ.StepRetryCount);

            occ.StepStatus = backoff > TimeSpan.Zero ? WorkflowStepStatus.Delayed : WorkflowStepStatus.Pending;
            occ.StepRetryCount++;
            occ.Exception = null;
            occ.Result = null;
            occ.Status = JobOccurrenceStatus.Queued;
            occ.EndTime = null;
            occ.DurationMs = null;

            if (backoff > TimeSpan.Zero)
                occ.StepScheduledAt = now.Add(backoff);

            occurrencesToUpdate.Add(occ);
        }

        var plan = WorkflowRunPlanner.Plan(run.Id, run.StartTime, stepDefinitions, workflowEdges, GetTaskStates(run), now, run.Input, GetRecordedNodes(run));
        var waitKeys = GetWaitKeys(run, stepDefinitions, workflowEdges, plan, now);

        // Failures nobody handles: steps without an edge from their error port, and nodes that could not be evaluated.
        // Node state is not stored, so it is worked out again on every pass.
        var failedOccs = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Failed && !plan.HandledFailures.Contains(o.WorkflowStepId!.Value)).ToList();
        var nodeErrors = plan.Nodes.Where(n => n.Value.Status == WorkflowStepStatus.Failed && !plan.HandledFailures.Contains(n.Key)).Select(n => n.Value.Error).ToList();

        if (failureStrategy == WorkflowFailureStrategy.StopOnFirstFailure && (failedOccs.Count > 0 || nodeErrors.Count > 0))
        {
            var reason = failedOccs.Count > 0
                ? $"Step(s) failed: {string.Join(", ", failedOccs.Select(o => stepDefinitions.GetValueOrDefault(o.WorkflowStepId!.Value)?.StepName ?? o.WorkflowStepId.ToString()))}"
                : string.Join(' ', nodeErrors);

            FailRun(run, now, reason, runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);

            // The plan still describes the nodes: the one that failed is recorded as failed, with its error and result.
            return new RunPass(plan, stepDefinitions, null, false);
        }

        // Find steps that are ready to execute
        var stepsToSkip = new List<JobOccurrence>();

        foreach (var occ in run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Pending))
        {
            var stepDef = stepDefinitions.GetValueOrDefault(occ.WorkflowStepId!.Value);

            // The run's version of the workflow has no such step (a definition edited without a version snapshot):
            // it can never run, so skip it rather than leave the run waiting for it.
            if (stepDef == null)
            {
                occ.StepStatus = WorkflowStepStatus.Skipped;
                occ.Status = JobOccurrenceStatus.Skipped;
                occ.EndTime = now;
                occ.Exception = $"Step {occ.WorkflowStepId} is not part of version {run.WorkflowVersion} of the workflow.";
                stepsToSkip.Add(occ);
                continue;
            }

            if (plan.Skipped.TryGetValue(stepDef.Id, out var skipReason))
            {
                occ.StepStatus = WorkflowStepStatus.Skipped;
                occ.Status = JobOccurrenceStatus.Skipped;
                occ.EndTime = now;
                occ.Exception = skipReason;
                stepsToSkip.Add(occ);

                _logger.Debug("Step {StepId} ({StepName}) skipped: {Reason}", stepDef.Id, stepDef.StepName, skipReason);
                continue;
            }

            if (!plan.Ready.Contains(stepDef.Id))
                continue;

            if (stepDef.DelaySeconds > 0 && occ.StepScheduledAt == null)
            {
                occ.StepStatus = WorkflowStepStatus.Delayed;
                occ.StepScheduledAt = now.AddSeconds(stepDef.DelaySeconds);
                occurrencesToUpdate.Add(occ);
                continue;
            }

            pendingDispatches.Add((run, occ, stepDef));
        }

        occurrencesToUpdate.AddRange(stepsToSkip);

        foreach (var occ in unpublished)
        {
            if (stepDefinitions.GetValueOrDefault(occ.WorkflowStepId!.Value) is { } stepDef)
            {
                _logger.Warning("Step occurrence {OccurrenceId} of run {RunId} was dispatched but not published. Publishing it now.", occ.Id, run.Id);
                pendingDispatches.Add((run, occ, stepDef));
            }
        }

        // Also check delayed steps that are now due
        foreach (var occ in run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Delayed && (o.StepScheduledAt == null || o.StepScheduledAt <= now)))
        {
            var stepDef = stepDefinitions.GetValueOrDefault(occ.WorkflowStepId!.Value);

            if (stepDef != null)
            {
                pendingDispatches.Add((run, occ, stepDef));
                continue;
            }

            occ.StepStatus = WorkflowStepStatus.Skipped;
            occ.Status = JobOccurrenceStatus.Skipped;
            occ.EndTime = now;
            occ.Exception = $"Step {occ.WorkflowStepId} is not part of version {run.WorkflowVersion} of the workflow.";
            occurrencesToUpdate.Add(occ);
        }

        // Check completion
        var allTasksComplete = run.StepOccurrences.All(o => o.StepStatus is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed or WorkflowStepStatus.Skipped or WorkflowStepStatus.Cancelled);
        var allVirtualNodesComplete = plan.Nodes.Values.All(n => n.IsFinal);

        if (allTasksComplete && allVirtualNodesComplete)
        {
            var hasFailures = failedOccs.Count > 0 || nodeErrors.Count > 0;
            // A failure an error edge handled, or steps skipped because of a failure, make the run partial. A step on a branch
            // that was not taken is the normal course of the run.
            var hasSkipped = plan.SkippedByFailure.Count > 0 || plan.HandledFailures.Count > 0;
            var hasCompleted = run.StepOccurrences.Any(o => o.StepStatus == WorkflowStepStatus.Completed);

            // Failures with no completions → Failed; failures alongside completions, or steps skipped because of a failure → PartiallyCompleted
            run.Status = hasFailures && !hasCompleted
                ? WorkflowStatus.Failed
                : hasFailures || hasSkipped
                    ? WorkflowStatus.PartiallyCompleted
                    : WorkflowStatus.Completed;

            if (hasFailures)
                run.Error = string.Join(' ', nodeErrors.Prepend("One or more steps failed."));

            run.EndTime = now;

            if (run.StartTime.HasValue)
                run.DurationMs = (long)(now - run.StartTime.Value).TotalMilliseconds;

            runsToUpdate.Add(run);

            _logger.Information("Workflow run {RunId} completed with status {Status}", run.Id, run.Status);
            return new RunPass(plan, stepDefinitions, null, started) { WaitKeys = waitKeys };
        }

        // Nothing is running or waiting for its time, nothing was dispatched or changed in this pass, and the run is
        // not finished: the remaining steps wait on steps that will never complete (cancelled outside the run, for
        // example). Without this the run would stay Running until its timeout, or for ever without one.
        var inFlight = plan.WaitingUntil != null || plan.Waiting.Count > 0 || run.StepOccurrences.Any(o => o.StepStatus is WorkflowStepStatus.Running or WorkflowStepStatus.Delayed);

        if (!inFlight && occurrencesToUpdate.Count == occurrenceChangesBefore && pendingDispatches.Count == dispatchesBefore)
        {
            var blocked = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Pending)
                                             .Select(o => stepDefinitions.GetValueOrDefault(o.WorkflowStepId!.Value)?.StepName ?? o.WorkflowStepId.ToString());

            FailRun(run, now, $"No step can run any more. Waiting for steps that will not complete: {string.Join(", ", blocked)}", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
        }

        // When the run continues by itself if nothing else happens.
        DateTime? wake = plan.WaitingUntil;

        foreach (var at in run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Delayed).Select(o => o.StepScheduledAt ?? now))
            wake = wake == null || at < wake ? at : wake;

        if (run.Workflow?.TimeoutSeconds > 0 && run.StartTime.HasValue && run.Status == WorkflowStatus.Running)
        {
            var timeout = run.StartTime.Value.AddSeconds(run.Workflow.TimeoutSeconds.Value + 1);
            wake = wake == null || timeout < wake ? timeout : wake;
        }

        return new RunPass(plan, stepDefinitions, wake, started) { WaitKeys = waitKeys };
    }
    internal static (Dictionary<Guid, WorkflowStepDefinition> Steps, List<WorkflowEdgeDefinition> Edges) ResolveRunDefinition(WorkflowRun run)
    {
        var workflow = run.Workflow;

        if (workflow == null)
            return ([], []);

        var definition = WorkflowVersioning.GetRunDefinition(workflow, run);

        return (definition?.Steps?.ToDictionary(s => s.Id) ?? [], definition?.Edges ?? []);
    }

    /// <summary>
    /// What expressions of the run can read.
    /// </summary>
    private static WorkflowExpressionContext CreateExpressionContext(WorkflowRun run, (Dictionary<Guid, WorkflowStepDefinition> Steps, List<WorkflowEdgeDefinition> Edges) definition, DateTime now)
    {
        var tasks = GetTaskStates(run);
        var plan = WorkflowRunPlanner.Plan(run.Id, run.StartTime, definition.Steps, definition.Edges, tasks, now, run.Input, GetRecordedNodes(run));

        return WorkflowRunPlanner.CreateContext(run.Id, run.StartTime, definition.Steps, tasks, id => plan.Nodes.GetValueOrDefault(id), run.Input);
    }

    /// <summary>
    /// The job's data with the step's input.
    /// </summary>
    /// <exception cref="FormatException">The input cannot be applied.</exception>
    private static string BuildStepData(string jobData, WorkflowStepDefinition stepDef, WorkflowRun run, DateTime now)
    {
        var definition = ResolveRunDefinition(run);

        if (!WorkflowUpgrader.HasVersion1Input(stepDef))
            return WorkflowTemplates.ApplyInput(jobData, stepDef.Input, CreateExpressionContext(run, definition, now), now);

        jobData = JobDataOverride.Merge(jobData, stepDef.JobDataOverride);

        return string.IsNullOrWhiteSpace(stepDef.DataMappings)
            ? jobData
            : StepDataMapping.Apply(jobData, stepDef.DataMappings, WorkflowGraph.GetUpstreamTasks(stepDef.Id, definition.Steps, definition.Edges), MapByStep(run.StepOccurrences));
    }

    private static Dictionary<Guid, WorkflowTaskState> GetTaskStates(WorkflowRun run)
        => MapByStep(run.StepOccurrences).ToDictionary(o => o.Key, o => WorkflowTaskState.From(o.Value));

    /// <summary>
    /// Every step occurrence must be bound to exactly one step. An occurrence that lost its binding (a partial update
    /// in 1.6.0 cleared WorkflowStepId) is bound again when its job identifies the step unambiguously.
    /// </summary>
    /// <returns>false with <paramref name="error"/> when the run's occurrences cannot be bound to its steps.</returns>
    private bool BindStepOccurrences(WorkflowRun run, Dictionary<Guid, WorkflowStepDefinition> stepDefinitions, List<JobOccurrence> repairedOccurrences, out string error)
    {
        error = null;

        var unbound = run.StepOccurrences.Where(o => o.WorkflowStepId == null).ToList();

        if (unbound.Count > 0)
        {
            var boundStepIds = run.StepOccurrences.Where(o => o.WorkflowStepId.HasValue).Select(o => o.WorkflowStepId!.Value).ToHashSet();
            var freeTaskSteps = stepDefinitions.Values.Where(s => s.NodeType == WorkflowNodeType.Task && s.JobId.HasValue && !boundStepIds.Contains(s.Id)).ToList();

            foreach (var occ in unbound)
            {
                var candidates = freeTaskSteps.Where(s => s.JobId == occ.JobId).ToList();

                if (candidates.Count != 1)
                {
                    error = $"Step occurrence {occ.Id} is not bound to a step of the workflow and its job ({occ.JobId}) matches {candidates.Count} unbound steps.";
                    return false;
                }

                occ.WorkflowStepId = candidates[0].Id;
                freeTaskSteps.Remove(candidates[0]);
                repairedOccurrences.Add(occ);

                _logger.Warning("Step occurrence {OccurrenceId} of workflow run {RunId} was not bound to a step; bound it to step {StepId} ({StepName}) by its job", occ.Id, run.Id, candidates[0].Id, candidates[0].StepName);
            }
        }

        var duplicate = run.StepOccurrences.GroupBy(o => o.WorkflowStepId!.Value).FirstOrDefault(g => g.Count() > 1);

        if (duplicate != null)
        {
            error = $"Step {duplicate.Key} has {duplicate.Count()} occurrences in this run.";
            return false;
        }

        return true;
    }

    /// <summary>
    /// A step is Running until its occurrence reaches a final status. Something that finishes the occurrence without
    /// mirroring the step status (the zombie detector before 1.6.2, a direct cancel) would leave the run waiting on
    /// it for ever, so the step status is taken from the occurrence's final status.
    /// </summary>
    private void ReconcileStepStatuses(WorkflowRun run, List<JobOccurrence> repairedOccurrences)
    {
        foreach (var occ in run.StepOccurrences.Where(o => o.StepStatus is null or WorkflowStepStatus.Running))
        {
            WorkflowStepStatus? mapped = occ.Status switch
            {
                JobOccurrenceStatus.Completed => WorkflowStepStatus.Completed,
                JobOccurrenceStatus.Failed or JobOccurrenceStatus.TimedOut or JobOccurrenceStatus.Unknown => WorkflowStepStatus.Failed,
                JobOccurrenceStatus.Cancelled => WorkflowStepStatus.Cancelled,
                JobOccurrenceStatus.Skipped => WorkflowStepStatus.Skipped,
                _ => null
            };

            if (mapped == null)
                continue;

            _logger.Warning("Step occurrence {OccurrenceId} of workflow run {RunId} is {Status} but its step was still {StepStatus}; set the step to {Mapped}", occ.Id, run.Id, occ.Status, occ.StepStatus, mapped);

            occ.StepStatus = mapped;
            repairedOccurrences.Add(occ);
        }
    }

    /// <summary>
    /// Whether the engine may still write a step occurrence row. A step that completed, or was skipped or cancelled
    /// (by a run cancel that raced this pass), must not be set back to Queued or dispatched again.
    /// </summary>
    private static bool IsStepRowWritable(JobOccurrenceConcurrencyExtensions.LockedOccurrenceRow row) => row.Status is not (JobOccurrenceStatus.Completed or JobOccurrenceStatus.Skipped or JobOccurrenceStatus.Cancelled);

    /// <summary>
    /// The run's step occurrences by step id. Unbound occurrences are left out, and of duplicates the first is kept;
    /// <see cref="BindStepOccurrences"/> fails a run with either before this matters.
    /// </summary>
    private static Dictionary<Guid, JobOccurrence> MapByStep(IEnumerable<JobOccurrence> occurrences)
    {
        var map = new Dictionary<Guid, JobOccurrence>();

        foreach (var occ in occurrences)
        {
            if (occ.WorkflowStepId is Guid stepId)
                map.TryAdd(stepId, occ);
        }

        return map;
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

    private static void SendDeadlineAlert(IAlertNotifier alertNotifier, WorkflowRun run)
        => alertNotifier?.SendFireAndForget(AlertType.WorkflowDeadlineMissed, new AlertPayload
        {
            Title = "Workflow deadline missed",
            Message = $"A run of workflow '{run.Workflow.Name}' has not finished {run.Workflow.DeadlineSeconds} seconds after it was due ({run.ScheduledAt ?? run.CreatedAt:yyyy-MM-dd HH:mm:ss} UTC).",
            Severity = AlertSeverity.Warning,
            Source = "WorkflowEngine",
            ActionLink = $"/workflows/{run.WorkflowId}/runs/{run.Id}",
            AdditionalData = new { runId = run.Id, workflowId = run.WorkflowId }
        });

    private void CancelRun(WorkflowRun run, DateTime now, string reason, List<WorkflowRun> runsToUpdate, List<JobOccurrence> occurrencesToUpdate, List<JobOccurrence> runningOccurrencesToCancel)
    {
        run.Status = WorkflowStatus.Cancelled;
        run.EndTime = now;
        run.Error = reason;

        if (run.StartTime.HasValue)
            run.DurationMs = (long)(now - run.StartTime.Value).TotalMilliseconds;

        var runningToCancel = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Running).ToList();

        var pendingToSkip = run.StepOccurrences.Where(o => o.StepStatus is WorkflowStepStatus.Pending or WorkflowStepStatus.Delayed).ToList();

        runningOccurrencesToCancel.AddRange(runningToCancel);

        foreach (var occ in runningToCancel)
        {
            occ.StepStatus = WorkflowStepStatus.Cancelled;
            occ.Status = JobOccurrenceStatus.Cancelled;
            occ.EndTime = now;
            occ.Exception = $"Step cancelled with the workflow run: {reason}";
        }

        foreach (var occ in pendingToSkip)
        {
            occ.StepStatus = WorkflowStepStatus.Skipped;
            occ.Status = JobOccurrenceStatus.Skipped;
            occ.EndTime = now;
            occ.Exception = $"Step skipped due to workflow cancellation: {reason}";
        }

        runsToUpdate.Add(run);
        occurrencesToUpdate.AddRange(runningToCancel);
        occurrencesToUpdate.AddRange(pendingToSkip);

        _logger.Warning("Workflow run {RunId} cancelled: {Reason}", run.Id, reason);
    }

    private void FailRun(WorkflowRun run, DateTime now, string reason, List<WorkflowRun> runsToUpdate, List<JobOccurrence> occurrencesToUpdate, List<JobOccurrence> runningOccurrencesToCancel)
    {
        run.Status = WorkflowStatus.Failed;
        run.EndTime = now;
        run.Error = reason;

        if (run.StartTime.HasValue)
            run.DurationMs = (long)(now - run.StartTime.Value).TotalMilliseconds;

        var runningToCancel = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Running).ToList();

        var pendingToSkip = run.StepOccurrences.Where(o => o.StepStatus is WorkflowStepStatus.Pending or WorkflowStepStatus.Delayed).ToList();

        runningOccurrencesToCancel.AddRange(runningToCancel);

        foreach (var occ in runningToCancel)
        {
            occ.StepStatus = WorkflowStepStatus.Cancelled;
            occ.Status = JobOccurrenceStatus.Cancelled;
            occ.EndTime = now;
            occ.Exception = $"Step cancelled because the workflow run failed: {reason}";
        }

        foreach (var occ in pendingToSkip)
        {
            occ.StepStatus = WorkflowStepStatus.Skipped;
            occ.Status = JobOccurrenceStatus.Skipped;
            occ.EndTime = now;
            occ.Exception = $"Step skipped due to workflow failure: {reason}";
        }

        runsToUpdate.Add(run);
        occurrencesToUpdate.AddRange(runningToCancel);
        occurrencesToUpdate.AddRange(pendingToSkip);

        _logger.Warning("Workflow run {RunId} failed: {Reason}", run.Id, reason);
    }

    /// <summary>
    /// What happened in a pass of a run.
    /// </summary>
    private sealed record RunPass(WorkflowRunPlan Plan, Dictionary<Guid, WorkflowStepDefinition> Steps, DateTime? Wake, bool Started)
    {
        /// <summary>
        /// What the nodes that started to wait in this pass wait for.
        /// </summary>
        public Dictionary<Guid, WaitKey> WaitKeys { get; init; } = [];

        public static RunPass Done { get; } = new(null, null, null, false);
    }

    /// <summary>
    /// What a waiting node waits for. <paramref name="Error"/> is set when its correlation could not be evaluated.
    /// </summary>
    private sealed record WaitKey(string EventName, string Correlation, string Error)
    {
        /// <summary>What an Approval node asks, or the input of a SubWorkflow, evaluated when it starts to wait.</summary>
        public string Input { get; init; }

        /// <summary>The workflow a SubWorkflow step runs, and its version.</summary>
        public (Guid WorkflowId, int? Version)? Child { get; init; }

        /// <summary>The run a SubWorkflow step started.</summary>
        public Guid? ChildRunId { get; init; }

        /// <summary>The steps a ForEach or TryCatch holds and runs instead of another workflow.</summary>
        public WorkflowDefinition Inline { get; init; }

        /// <summary>The outcome of a node that is done as soon as it starts: a ForEach without items.</summary>
        public WorkflowNodeOutcome Immediate { get; init; }
    }

    /// <summary>
    /// What the nodes that start to wait in this pass wait for. The correlation is evaluated once, when the wait starts.
    /// </summary>
    private static Dictionary<Guid, WaitKey> GetWaitKeys(WorkflowRun run, Dictionary<Guid, WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges, WorkflowRunPlan plan, DateTime now)
    {
        var keys = new Dictionary<Guid, WaitKey>();
        WorkflowExpressionContext context = null;

        foreach (var (stepId, since) in plan.Waiting)
        {
            if (run.StepRuns.Exists(r => r.StepId == stepId && r.Iteration == 0 && r.Status == WorkflowStepStatus.Running) || !steps.TryGetValue(stepId, out var step))
                continue;

            var eventName = step.NodeType == WorkflowNodeType.WaitForEvent ? step.Config?["eventName"]?.GetValue<string>() : null;

            try
            {
                if (step.NodeType == WorkflowNodeType.Agent)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    // The input is data for the model: evaluated once, when the agent starts.
                    var input = step.Input == null ? new JsonObject() : WorkflowTemplates.Evaluate(step.Input, "Input", context, since);

                    keys[stepId] = new WaitKey(null, null, null) { Input = input?.ToJsonString() ?? "{}" };

                    continue;
                }

                if (step.NodeType == WorkflowNodeType.ForEach)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    var request = WorkflowForEach.CreateRequest(step.Config, step.Input, context, since);

                    var inline = WorkflowInlineBody.HasBody(step.Config) ? WorkflowInlineBody.Read(step.Config) : null;

                    keys[stepId] = new WaitKey(null, null, null)
                    {
                        Input = WorkflowForEach.Serialize(request),
                        Child = inline == null ? WorkflowDefinitionRules.ReadWorkflowReference(step.Config) : null,
                        Inline = inline,
                        Immediate = request.Items.Count == 0 ? new WorkflowNodeOutcome(WorkflowStepStatus.Completed, WorkflowRunPlanner.DonePort, since, Result: "[]") : null,
                    };

                    continue;
                }

                if (step.NodeType == WorkflowNodeType.SubWorkflow)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    var input = step.Input == null ? new JsonObject() : WorkflowTemplates.Evaluate(step.Input, "Input", context, since);

                    keys[stepId] = new WaitKey(null, null, null) { Input = input?.ToJsonString() ?? "null", Child = WorkflowDefinitionRules.ReadWorkflowReference(step.Config) };

                    continue;
                }

                // Runs the steps it holds as a run of their own; a failure there takes its error port, the catch branch.
                if (step.NodeType == WorkflowNodeType.TryCatch)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    // Without an input of its own the body reads the input of the run.
                    var input = step.Input == null ? null : WorkflowTemplates.Evaluate(step.Input, "Input", context, since);

                    keys[stepId] = new WaitKey(null, null, null) { Input = input?.ToJsonString() ?? run.Input ?? "{}", Inline = WorkflowInlineBody.Read(step.Config) };

                    continue;
                }

                if (step.NodeType == WorkflowNodeType.Approval)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    keys[stepId] = new WaitKey(null, null, null) { Input = WorkflowApprovals.CreateInput(step.Config, context, since).ToJsonString() };

                    continue;
                }

                // Runs in ExecuteKvNodesAsync once the pass is planned; the request is what it does.
                if (step.NodeType == WorkflowNodeType.KvStore)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    keys[stepId] = new WaitKey(null, null, null) { Input = WorkflowKvNodes.Serialize(WorkflowKvNodes.CreateRequest(step.Config, context, since)) };

                    continue;
                }

                // Runs in WorkflowKnowledgeService: it calls the embedding model, which must not hold up the pass.
                if (step.NodeType == WorkflowNodeType.Knowledge)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    keys[stepId] = new WaitKey(null, null, null) { Input = WorkflowKnowledgeNodes.Serialize(WorkflowKnowledgeNodes.CreateRequest(step.Config, context, since, run.WorkflowId)) };

                    continue;
                }

                // Runs in ExecuteKvNodesAsync too: reading or writing a file is done before the pass is saved.
                if (step.NodeType == WorkflowNodeType.FileData)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    keys[stepId] = new WaitKey(null, null, null) { Input = WorkflowFileNodes.Serialize(WorkflowFileNodes.CreateRequest(step.Config, context, since)) };

                    continue;
                }

                string correlation = null;

                if (step.Config?["correlation"] is JsonNode template)
                {
                    context ??= CreateExpressionContext(run, (steps, edges), now);

                    var value = WorkflowTemplates.Evaluate(template, "Config.correlation", context, since);

                    correlation = value is JsonValue text && text.GetValueKind() == System.Text.Json.JsonValueKind.String ? text.GetValue<string>() : value?.ToJsonString();

                    // A configured correlation that comes out empty would make the node take any event (null), or none at
                    // all (an event's empty correlation is no correlation): it fails instead.
                    if (string.IsNullOrWhiteSpace(correlation))
                        throw new FormatException("Config.correlation: The correlation is empty.");
                }

                if (correlation?.Length > 200)
                    throw new FormatException("Config.correlation: The correlation is longer than 200 characters.");

                keys[stepId] = new WaitKey(eventName, correlation, null);
            }
            // FormatException and InvalidOperationException (text that is not valid Unicode) are expected; anything else an
            // expression throws (an overflow, say) fails this node too, not the whole run.
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                keys[stepId] = new WaitKey(eventName, null, $"Step '{step.StepName}' failed: {ex.Message}");
            }
        }

        return keys;
    }

    /// <summary>
    /// Runs the KV and file data nodes that started in this pass and gives each its outcome, so it is recorded as done with the pass.
    /// Returns the runs that ran one: they are due again at once.
    /// </summary>
    private async Task<HashSet<Guid>> ExecuteKvNodesAsync(AsyncServiceScope scope, List<WorkflowRun> runs, Dictionary<Guid, RunPass> passes, DateTime now, CancellationToken cancellationToken)
    {
        var ran = new HashSet<Guid>();

        foreach (var run in runs.Where(r => r.Status is WorkflowStatus.Pending or WorkflowStatus.Running))
        {
            if (!passes.TryGetValue(run.Id, out var pass) || pass.Plan == null)
                continue;

            foreach (var (stepId, key) in pass.WaitKeys.ToList())
            {
                var nodeType = pass.Steps.GetValueOrDefault(stepId)?.NodeType;

                if (key.Error != null || key.Immediate != null || nodeType is not (WorkflowNodeType.KvStore or WorkflowNodeType.FileData))
                    continue;

                WorkflowNodeOutcome outcome;

                try
                {
                    outcome = nodeType == WorkflowNodeType.FileData
                        ? await Services.Files.WorkflowFileSupport.ExecuteAsync(scope.ServiceProvider, run.ProjectId, run.Id, key.Input, now, cancellationToken)
                        : await Services.KeyValue.WorkflowKvSupport.ExecuteAsync(scope.ServiceProvider, run.ProjectId, key.Input, $"workflow:{run.Workflow?.Name ?? run.WorkflowId.ToString()}", now, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                // Whatever one node throws fails that node, which follows its error port: it must not fail the pass of
                // every other run, again on every pass.
                catch (Exception ex)
                {
                    var stepName = pass.Steps.GetValueOrDefault(stepId)?.StepName;

                    _logger.Warning(ex, "Step {StepName} of workflow run {RunId} failed", stepName, run.Id);

                    outcome = new WorkflowNodeOutcome(WorkflowStepStatus.Failed, At: now, Error: $"Step '{stepName}' failed: {ex.Message}");
                }

                pass.WaitKeys[stepId] = key with { Immediate = outcome };
                ran.Add(run.Id);
            }
        }

        return ran;
    }

    /// <summary>
    /// The payload store, and the outputs read from it for the runs of a pass, by reference.
    /// </summary>
    private sealed record PayloadAccess(IWorkflowPayloadStore Store, Dictionary<string, string> Loaded);

    /// <summary>
    /// Reads the outputs of the step runs that are in the payload store into them.
    /// </summary>
    private static async Task<Dictionary<string, string>> LoadPayloadsAsync(IWorkflowPayloadStore store, List<WorkflowRun> runs, CancellationToken cancellationToken)
    {
        var stored = runs.SelectMany(r => r.StepRuns).Where(s => s.PayloadRef != null || s.InputRef != null).ToList();

        if (store == null || stored.Count == 0)
            return [];

        var loaded = await store.LoadAsync(stored.SelectMany(s => new[] { s.PayloadRef, s.InputRef }).Where(r => r != null), cancellationToken);

        foreach (var row in stored)
        {
            if (row.PayloadRef != null)
                row.Output = loaded.GetValueOrDefault(row.PayloadRef);

            if (row.InputRef != null)
                row.Input = loaded.GetValueOrDefault(row.InputRef);
        }

        return loaded;
    }

    /// <summary>
    /// Moves a large input and output of a step run to be written to the payload store. One that did not change keeps
    /// its reference.
    /// </summary>
    private static async Task OffloadAsync(WorkflowStepRun row, PayloadAccess payloads, CancellationToken cancellationToken)
    {
        if (payloads.Store == null)
            return;

        if (!IWorkflowPayloadStore.IsLarge(row.Output))
            row.PayloadRef = null;
        else
        {
            if (row.PayloadRef == null || payloads.Loaded.GetValueOrDefault(row.PayloadRef) != row.Output)
                row.PayloadRef = await payloads.Store.SaveAsync(row.ProjectId, row.RunId, row.Output, cancellationToken);

            row.Output = null;
        }

        if (!IWorkflowPayloadStore.IsLarge(row.Input))
            row.InputRef = null;
        else
        {
            if (row.InputRef == null || payloads.Loaded.GetValueOrDefault(row.InputRef) != row.Input)
                row.InputRef = await payloads.Store.SaveAsync(row.ProjectId, row.RunId, row.Input, cancellationToken);

            row.Input = null;
        }
    }

    /// <summary>
    /// Deepest nesting of runs started by steps.
    /// </summary>
    public const int MaxRunDepth = 5;

    /// <summary>
    /// What the SubWorkflow and ForEach steps start in a pass.
    /// </summary>
    /// <param name="Runs">The runs they start.</param>
    /// <param name="Iterations">The step runs of the ForEach items they start, or that could not start.</param>
    /// <param name="WakeNow">Runs to look at again at once: an item of theirs could not start.</param>
    private sealed record ChildLaunches(List<WorkflowRun> Runs, List<WorkflowStepRun> Iterations, HashSet<Guid> WakeNow)
    {
        public static ChildLaunches None => new([], [], []);
    }

    /// <summary>
    /// Creates, in memory, the runs that SubWorkflow steps starting to wait in this pass start, and the runs of the next
    /// items of waiting ForEach steps. A SubWorkflow whose run cannot be started fails with the reason; a ForEach item
    /// whose run cannot be started fails alone.
    /// </summary>
    private static async Task<ChildLaunches> CreateChildRunsAsync(FulowDbContext dbContext, List<WorkflowRun> runs, Dictionary<Guid, RunPass> passes, DateTime now, CancellationToken cancellationToken)
    {
        var launches = new List<(WorkflowRun Run, Guid StepId, (Guid WorkflowId, int? Version) Target, WorkflowDefinition Inline, string Input, int Iteration)>();

        foreach (var run in runs.Where(r => passes.GetValueOrDefault(r.Id)?.Plan != null && r.Status is WorkflowStatus.Pending or WorkflowStatus.Running))
        {
            var pass = passes[run.Id];

            foreach (var (stepId, key) in pass.WaitKeys.Where(k => k.Value.Child != null && k.Value.Error == null && pass.Steps.GetValueOrDefault(k.Key)?.NodeType == WorkflowNodeType.SubWorkflow))
                launches.Add((run, stepId, key.Child.Value, null, key.Input, 0));

            // A TryCatch runs its body as a run of the same workflow that carries the body as its definition.
            foreach (var (stepId, key) in pass.WaitKeys.Where(k => k.Value.Inline != null && k.Value.Error == null && pass.Steps.GetValueOrDefault(k.Key)?.NodeType == WorkflowNodeType.TryCatch))
                launches.Add((run, stepId, (run.WorkflowId, run.WorkflowVersion), key.Inline, key.Input, 0));

            foreach (var stepId in pass.Plan.Waiting.Keys)
            {
                if (pass.Steps.GetValueOrDefault(stepId) is not { NodeType: WorkflowNodeType.ForEach } step)
                    continue;

                var key = pass.WaitKeys.GetValueOrDefault(stepId);
                var head = run.StepRuns.Find(s => s.StepId == stepId && s.Iteration == 0);

                if (key?.Error != null || key?.Immediate != null || (key == null && head?.Status != WorkflowStepStatus.Running))
                    continue;

                if (WorkflowForEach.Read(key?.Input ?? head?.Input) is not { } request)
                    continue;

                (Guid, int?) target;
                WorkflowDefinition inline;

                try
                {
                    // The steps it holds, or another workflow: the run's definition does not change, so later passes read the same.
                    inline = key?.Inline ?? (WorkflowInlineBody.HasBody(step.Config) ? WorkflowInlineBody.Read(step.Config) : null);
                    target = inline != null ? (run.WorkflowId, run.WorkflowVersion) : key?.Child ?? WorkflowDefinitionRules.ReadWorkflowReference(step.Config);
                }
                catch (FormatException)
                {
                    continue;
                }

                foreach (var (iteration, input) in WorkflowForEach.GetNext(request, [.. run.StepRuns.Where(s => s.StepId == stepId && s.Iteration > 0)]))
                    launches.Add((run, stepId, target, inline, input?.ToJsonString() ?? "null", iteration));
            }
        }

        if (launches.Count == 0)
            return ChildLaunches.None;

        var workflowIds = launches.Select(l => l.Target.WorkflowId).Distinct().ToList();
        var workflows = await dbContext.Workflows.AsNoTracking().Where(w => workflowIds.Contains(w.Id)).Select(Workflow.Projections.Detail).ToDictionaryAsync(w => w.Id, cancellationToken);
        var jobIds = launches.Select(l => l.Inline ?? (workflows.GetValueOrDefault(l.Target.WorkflowId) is { } w ? WorkflowVersioning.GetRunDefinition(w, l.Target.Version ?? w.Version) : null))
                             .SelectMany(d => d?.Steps ?? [])
                             .Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();
        var jobs = await dbContext.ScheduledJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).Select(j => new ScheduledJob { Id = j.Id, JobNameInWorker = j.JobNameInWorker, DisplayName = j.DisplayName }).ToDictionaryAsync(j => j.Id, cancellationToken);
        var created = ChildLaunches.None;

        foreach (var (run, stepId, (workflowId, version), inline, inputJson, iteration) in launches)
        {
            var step = passes[run.Id].Steps[stepId];
            string error = null;
            WorkflowRun child = null;

            if (!workflows.TryGetValue(workflowId, out var workflow) || workflow.ProjectId != run.ProjectId)
                error = "The workflow to run does not exist in this project.";
            else if (inline != null)
            {
                // The steps the node holds: they run in a run of the same workflow that carries them as its definition.
                if (run.Depth + 1 > MaxRunDepth)
                    error = $"Runs can be nested {MaxRunDepth} deep.";
                else if (inline.Steps.Find(s => s.NodeType == WorkflowNodeType.Task && (s.JobId is not Guid jobId || !jobs.ContainsKey(jobId))) is { } missing)
                    error = $"Step '{missing.StepName ?? missing.Key}' inside step '{step.StepName}' has no job.";
                else
                {
                    var reason = iteration == 0 ? $"Body of step '{step.StepName}' of run {run.Id}" : $"Item {iteration} of step '{step.StepName}' of run {run.Id}";

                    child = WorkflowRunFactory.Create(workflow, inline, run.WorkflowVersion, reason, now, jobs);
                    child.Input = inputJson;
                    child.IsTest = run.IsTest;
                    child.TestDefinition = inline;
                    child.ParentRunId = run.Id;
                    child.ParentStepId = stepId;
                    child.ParentIteration = iteration;
                    child.Depth = run.Depth + 1;
                    // A run a step starts is part of the trigger chain of its parent: the jobs and runs it ends start flow
                    // triggers at the parent's depth, so a chain cannot restart its count by going through a child run.
                    child.TriggerDepth = run.TriggerDepth;
                    child.Workflow = null;
                    created.Runs.Add(child);
                }
            }
            else if (!workflow.IsActive)
                error = $"The workflow '{workflow.Name}' is not active.";
            else if (version != null && version != workflow.Version && workflow.Versions?.Exists(v => v.Version == version) != true)
                error = $"The workflow '{workflow.Name}' has no version {version}.";
            else if (run.Depth + 1 > MaxRunDepth)
                error = $"Runs can be nested {MaxRunDepth} deep.";
            else
            {
                var definition = WorkflowVersioning.GetRunDefinition(workflow, version ?? workflow.Version);
                var input = JsonNode.Parse(inputJson);

                if (definition?.Steps is not { Count: > 0 })
                    error = $"The workflow '{workflow.Name}' has no steps.";
                else if (definition.Steps.Find(s => s.NodeType == WorkflowNodeType.Task && (s.JobId is not Guid jobId || !jobs.ContainsKey(jobId))) is { } missing)
                    error = $"Step '{missing.StepName}' of the workflow '{workflow.Name}' has no job.";
                else if (WorkflowInputSchema.Validate(definition.InputSchema, input) is { Count: > 0 } inputErrors)
                    error = $"The input does not fit the workflow '{workflow.Name}'. {string.Join(' ', inputErrors)}";
                else
                {
                    var reason = iteration == 0 ? $"Started by step '{step.StepName}' of run {run.Id}" : $"Item {iteration} of step '{step.StepName}' of run {run.Id}";

                    child = WorkflowRunFactory.Create(workflow, definition, version ?? workflow.Version, reason, now, jobs);
                    child.Input = inputJson;
                    child.ParentRunId = run.Id;
                    child.ParentStepId = stepId;
                    child.ParentIteration = iteration;
                    child.Depth = run.Depth + 1;
                    // A run a step starts is part of the trigger chain of its parent: the jobs and runs it ends start flow
                    // triggers at the parent's depth, so a chain cannot restart its count by going through a child run.
                    child.TriggerDepth = run.TriggerDepth;
                    child.Workflow = null;
                    created.Runs.Add(child);
                }
            }

            if (iteration == 0)
            {
                var key = passes[run.Id].WaitKeys[stepId];

                passes[run.Id].WaitKeys[stepId] = key with { Error = error == null ? null : $"Step '{step.StepName}' failed: {error}", ChildRunId = child?.Id };

                continue;
            }

            created.Iterations.Add(new WorkflowStepRun
            {
                Id = Guid.CreateVersion7(),
                ProjectId = run.ProjectId,
                RunId = run.Id,
                StepId = stepId,
                StepKey = step.Key,
                NodeType = WorkflowNodeType.ForEach,
                Iteration = iteration,
                Status = child == null ? WorkflowStepStatus.Failed : WorkflowStepStatus.Running,
                Port = child == null ? WorkflowRunPlanner.ErrorPort : null,
                Input = inputJson,
                Error = error,
                ChildRunId = child?.Id,
                StartedAt = now,
                EndedAt = child == null ? now : null,
                UpdatedAt = now,
            });

            if (child == null)
                created.WakeNow.Add(run.Id);
        }

        return created;
    }

    /// <summary>
    /// Gives the outcome of child runs that ended in this pass to the steps that started them.
    /// </summary>
    /// <returns>The runs of those steps.</returns>
    private static async Task<List<Guid>> CompleteParentStepsAsync(FulowDbContext dbContext, List<WorkflowRun> runsToUpdate, Dictionary<Guid, RunPass> passes, PayloadAccess payloads, DateTime now, CancellationToken cancellationToken)
    {
        var parents = new List<Guid>();

        foreach (var run in runsToUpdate.Distinct().Where(r => r.ParentRunId != null && r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running)))
        {
            var output = GetRunResults(run, passes.GetValueOrDefault(run.Id)).ToJsonString();
            var (status, port, error) = WorkflowChildRuns.GetParentOutcome(run.Status, run.Error);
            var iteration = run.ParentIteration ?? 0;
            string payloadRef = null;

            if (payloads.Store != null && IWorkflowPayloadStore.IsLarge(output))
            {
                payloadRef = await payloads.Store.SaveAsync(run.ProjectId, run.ParentRunId.Value, output, cancellationToken);
                output = null;
            }

            var changed = await dbContext.WorkflowStepRuns.Where(s => s.RunId == run.ParentRunId && s.StepId == run.ParentStepId && s.Iteration == iteration && s.ChildRunId == run.Id && s.Status == WorkflowStepStatus.Running)
                                                          .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status)
                                                                                    .SetProperty(r => r.Port, port)
                                                                                    .SetProperty(r => r.Output, output)
                                                                                    .SetProperty(r => r.PayloadRef, payloadRef)
                                                                                    .SetProperty(r => r.Error, error)
                                                                                    .SetProperty(r => r.EndedAt, (DateTime?)now)
                                                                                    .SetProperty(r => r.UpdatedAt, now), cancellationToken);

            // A workflow an agent started as a tool: the agent goes on.
            if (changed == 0)
            {
                changed = await dbContext.WorkflowStepRuns.Where(s => s.RunId == run.ParentRunId && s.StepId == run.ParentStepId && s.Iteration == 0 && s.NodeType == WorkflowNodeType.Agent && s.Status == WorkflowStepStatus.Running)
                                                          .ExecuteUpdateAsync(s => s.SetProperty(r => r.WakeAt, (DateTime?)now), cancellationToken);

                continue;
            }

            parents.Add(run.ParentRunId.Value);
        }

        return parents;
    }

    /// <summary>
    /// The results of the steps of a run that no other step follows, by step key.
    /// </summary>
    internal static JsonObject GetRunResults(WorkflowRun run) => GetRunResults(run, null);

    private static JsonObject GetRunResults(WorkflowRun run, RunPass pass)
    {
        var (steps, edges) = pass?.Steps != null ? (pass.Steps, ResolveRunDefinition(run).Edges) : ResolveRunDefinition(run);
        var sources = edges.Select(e => e.SourceStepId).ToHashSet();
        var results = new JsonObject();

        foreach (var step in steps.Values.Where(s => !sources.Contains(s.Id)))
        {
            string result;

            if (step.NodeType == WorkflowNodeType.Task)
                result = run.StepOccurrences.Find(o => o.WorkflowStepId == step.Id && o.StepStatus == WorkflowStepStatus.Completed)?.Result;
            else if (pass?.Plan != null)
                result = pass.Plan.Nodes.GetValueOrDefault(step.Id) is { Status: WorkflowStepStatus.Completed } node ? node.Result : null;
            else
                result = run.StepRuns.Find(r => r.StepId == step.Id && r.Iteration == 0 && r.Status == WorkflowStepStatus.Completed)?.Output;

            if (result == null)
                continue;

            try
            {
                results[step.Key] = JsonNode.Parse(result);
            }
            catch (System.Text.Json.JsonException)
            {
                results[step.Key] = result;
            }
        }

        return results;
    }

    /// <summary>
    /// Recorded outcomes of the nodes without a job.
    /// </summary>
    private static Dictionary<Guid, WorkflowNodeOutcome> GetRecordedNodes(WorkflowRun run)
        => run.StepRuns.Where(r => r.Iteration == 0 && r.OccurrenceId == null)
                       .DistinctBy(r => r.StepId)
                       .ToDictionary(r => r.StepId, r => SettleForEach(run, r) ?? new WorkflowNodeOutcome(r.Status, r.Port, r.EndedAt, Error: r.Error, Result: r.Output));

    /// <summary>
    /// The outcome of a waiting ForEach whose items have all ended, which it takes now, so what follows it is planned in
    /// this pass. Null for any other step run.
    /// </summary>
    private static WorkflowNodeOutcome SettleForEach(WorkflowRun run, WorkflowStepRun head)
        => head is { Iteration: 0, NodeType: WorkflowNodeType.ForEach, Status: WorkflowStepStatus.Running } && WorkflowForEach.Read(head.Input) is { } request
            ? WorkflowForEach.Settle(request, [.. run.StepRuns.Where(s => s.StepId == head.StepId && s.Iteration > 0)])
            : null;

    /// <summary>
    /// Locks the claimed runs for the transaction and returns those whose claim this instance does not hold any more.
    /// </summary>
    private async Task<HashSet<Guid>> GetLostClaimsAsync(FulowDbContext dbContext, List<WorkflowRun> runs, CancellationToken cancellationToken)
    {
        var ids = runs.Select(r => r.Id).ToArray();

        var held = await dbContext.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM "WorkflowRuns" WHERE "Id" = ANY({ids}) AND "ClaimedBy" = {_instanceId} ORDER BY "Id" FOR NO KEY UPDATE""").ToListAsync(cancellationToken);

        var lost = ids.Except(held).ToHashSet();

        if (lost.Count > 0)
            _logger.Warning("Workflow engine {InstanceId} lost the claim of {Count} runs during a pass. Their changes are dropped.", _instanceId, lost.Count);

        return lost;
    }

    /// <summary>
    /// Runs started in this pass that would go over the limit of their workflow, counted under a lock of the workflow.
    /// </summary>
    private static async Task<HashSet<Guid>> GateStartsAsync(FulowDbContext dbContext, IEnumerable<WorkflowRun> runs, Dictionary<Guid, RunPass> passes, CancellationToken cancellationToken)
    {
        var gated = new HashSet<Guid>();

        // Workflows in the order of their ids: two passes that start runs of the same workflows take their locks in one order.
        // A keyed workflow is counted per key value (P6): a key only competes with runs of the same key.
        foreach (var group in runs.Where(r => passes.GetValueOrDefault(r.Id)?.Started == true && r.Status == WorkflowStatus.Running && !IsBodyRun(r)).GroupBy(r => (r.WorkflowId, Key: KeyedValue(r))).OrderBy(g => g.Key.WorkflowId).ThenBy(g => g.Key.Key, StringComparer.Ordinal))
        {
            // CancelInProgress made room by cancelling older runs of the key in this pass already.
            if (WorkflowOverlap.GetLimit(group.First().Workflow) is not int limit || group.First().Workflow.OverlapPolicy == WorkflowOverlapPolicy.CancelInProgress)
                continue;

            var starting = group.Select(r => r.Id).ToArray();
            var workflowId = group.Key.WorkflowId;
            var keyValue = group.Key.Key;
            var key = keyValue == null ? workflowId.ToString() : $"{workflowId}:{keyValue}";

            await dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);

            var running = keyValue == null
                ? await dbContext.Database.SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM "WorkflowRuns" WHERE "WorkflowId" = {workflowId} AND "Status" = 1 AND "Id" <> ALL({starting}) AND NOT ("ParentRunId" IS NOT NULL AND "TestDefinition" IS NOT NULL)""").SingleAsync(cancellationToken)
                : await dbContext.Database.SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM "WorkflowRuns" WHERE "WorkflowId" = {workflowId} AND "ConcurrencyKey" = {keyValue} AND "Status" = 1 AND "Id" <> ALL({starting}) AND NOT ("ParentRunId" IS NOT NULL AND "TestDefinition" IS NOT NULL)""").SingleAsync(cancellationToken);

            foreach (var run in group.OrderBy(r => r.ScheduledAt ?? r.CreatedAt).ThenBy(r => r.Id).Skip(Math.Max(0, limit - running)))
                gated.Add(run.Id);
        }

        return gated;

        static string KeyedValue(WorkflowRun run) => string.IsNullOrWhiteSpace(run.Workflow?.ConcurrencyKey) ? null : run.ConcurrencyKey;
    }

    /// <summary>
    /// Whether the run runs the steps a ForEach or TryCatch holds: part of the run that started it, so it does not count
    /// against the limits of the workflow.
    /// </summary>
    internal static bool IsBodyRun(WorkflowRun run) => run.ParentRunId != null && run.TestDefinition != null;

    /// <summary>
    /// Records the state of every step and node of the runs, in the caller's transaction.
    /// </summary>
    /// <returns>Step runs that were added or changed.</returns>
    private static async Task<List<WorkflowStepRun>> SaveStepRunsAsync(FulowDbContext dbContext, IEnumerable<WorkflowRun> runs, Dictionary<Guid, RunPass> passes, PayloadAccess payloads, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var changes = new List<WorkflowStepRun>();

        foreach (var run in runs)
        {
            var pass = passes.GetValueOrDefault(run.Id);
            var steps = pass?.Steps ?? ResolveRunDefinition(run).Steps;
            var existing = run.StepRuns.Where(r => r.Iteration == 0).DistinctBy(r => r.StepId).ToDictionary(r => r.StepId);

            foreach (var step in steps.Values)
            {
                existing.TryGetValue(step.Id, out var current);

                var desired = Describe(run, step, pass, current, now);

                if (current == null)
                {
                    desired.Id = Guid.CreateVersion7();
                    desired.ProjectId = run.ProjectId;
                    desired.RunId = run.Id;
                    desired.StepId = step.Id;
                    desired.CreationDate = now;
                    desired.UpdatedAt = now;

                    // The entity alone: the runs read with it share their workflow, which must not be attached twice.
                    dbContext.Entry(desired).State = EntityState.Added;
                    run.StepRuns.Add(desired);
                    changes.Add(desired);
                }
                else if (!IsSameState(current, desired))
                {

                    current.StepKey = desired.StepKey;
                    current.Attempt = desired.Attempt;
                    current.Status = desired.Status;
                    current.Port = desired.Port;
                    current.Error = desired.Error;
                    current.StartedAt = desired.StartedAt;
                    current.EndedAt = desired.EndedAt;
                    current.WakeAt = desired.WakeAt;
                    current.OccurrenceId = desired.OccurrenceId;
                    current.PublishedAt = desired.PublishedAt;
                    current.EventName = desired.EventName;
                    current.Correlation = desired.Correlation;
                    current.Input = desired.Input;
                    current.NodeType = desired.NodeType;
                    current.ChildRunId = desired.ChildRunId;

                    if (desired.OccurrenceId == null)
                        current.Output = desired.Output;
                    current.UpdatedAt = now;

                    dbContext.Entry(current).State = EntityState.Modified;
                    changes.Add(current);
                }
            }
        }

        // A large input or output goes to the payload store.
        foreach (var row in changes)
            await OffloadAsync(row, payloads, cancellationToken);

        if (changes.Count > 0)
        {
            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
        }

        return changes;
    }

    /// <summary>
    /// The state a step or node of the run is in now.
    /// </summary>
    private static WorkflowStepRun Describe(WorkflowRun run, WorkflowStepDefinition step, RunPass pass, WorkflowStepRun current, DateTime now)
    {
        var plan = pass?.Plan;

        if (step.NodeType != WorkflowNodeType.Task)
        {
            // Without a plan (the run ended in this pass) a ForEach whose items have all ended still takes its outcome.
            var node = plan?.Nodes.GetValueOrDefault(step.Id)
                       ?? (current == null ? null : SettleForEach(run, current))
                       ?? (current == null ? new WorkflowNodeOutcome(WorkflowStepStatus.Pending) : new WorkflowNodeOutcome(current.Status, current.Port, current.EndedAt, Error: current.Error, Result: current.Output));
            var waiting = node.Status == WorkflowStepStatus.Running && plan?.Waiting.ContainsKey(step.Id) == true;
            var key = pass?.WaitKeys.GetValueOrDefault(step.Id);

            // The correlation could not be evaluated: the node fails, and with it the run, on its next pass.
            if (waiting && key?.Error != null)
                node = new WorkflowNodeOutcome(WorkflowStepStatus.Failed, At: now, Error: key.Error);
            else if (waiting && key?.Immediate != null)
                node = key.Immediate;

            var final = node.IsFinal;

            // A finished run did not reach what is still pending.
            var cutShort = !final && run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running);
            var status = cutShort
                ? (run.Status == WorkflowStatus.Cancelled ? WorkflowStepStatus.Cancelled : WorkflowStepStatus.Skipped)
                : node.Status;

            // A node the run had started (a Delay or a wait) keeps when it started and ends with the run.
            var startedAt = waiting || status == WorkflowStepStatus.Delayed ? node.At : final ? current?.StartedAt ?? node.At : cutShort ? current?.StartedAt : null;
            var endedAt = final ? node.At : cutShort && startedAt != null ? run.EndTime ?? now : null;

            DateTime? wakeAt = null;

            // Only a delay the run reached waits; one it has not reached has no time to wake at.
            if (status == WorkflowStepStatus.Delayed && step.NodeType == WorkflowNodeType.Delay)
                wakeAt = plan?.WaitingUntil;
            else if (!final && step.NodeType is WorkflowNodeType.Agent or WorkflowNodeType.Knowledge)
                wakeAt = waiting && key != null ? now : current?.WakeAt; // When the agent or knowledge service goes on with it.
            else if (waiting && step.NodeType is WorkflowNodeType.WaitForEvent or WorkflowNodeType.Approval && WorkflowRunPlanner.ReadTimeoutSeconds(step.Config) is int timeout)
                wakeAt = node.At?.AddSeconds(timeout);

            return new WorkflowStepRun
            {
                StepKey = step.Key,
                Status = status,
                Port = node.Port,
                Error = Truncate(node.Error),
                StartedAt = startedAt,
                EndedAt = endedAt,
                WakeAt = wakeAt,
                EventName = key?.EventName ?? current?.EventName,
                Correlation = key != null ? key.Correlation : current?.Correlation,
                Input = key?.Input ?? current?.Input,
                Output = node.Result ?? current?.Output,
                Attempt = current?.Attempt ?? 0,
                NodeType = step.NodeType,
                ChildRunId = key?.ChildRunId ?? current?.ChildRunId,
            };
        }

        var occurrence = run.StepOccurrences.FirstOrDefault(o => o.WorkflowStepId == step.Id);

        if (occurrence == null)
            return new WorkflowStepRun { StepKey = step.Key, Status = WorkflowStepStatus.Pending, NodeType = step.NodeType };

        var stepStatus = occurrence.StepStatus ?? WorkflowStepStatus.Pending;
        var dispatched = stepStatus == WorkflowStepStatus.Running && occurrence.Status == JobOccurrenceStatus.Queued;

        // Published unless it was dispatched in this pass (the attempt or the dispatch changed). Steps of runs created
        // before step runs existed were published by the version that dispatched them.
        DateTime? publishedAt = current != null && current.Attempt == occurrence.StepAttempt && current.Status == WorkflowStepStatus.Running
            ? current.PublishedAt
            : dispatched && occurrence.LastHeartbeat >= now.AddSeconds(-1) ? null : occurrence.LastHeartbeat ?? now;

        return new WorkflowStepRun
        {
            StepKey = step.Key,
            Attempt = occurrence.StepAttempt,
            Status = stepStatus,
            Port = stepStatus switch { WorkflowStepStatus.Completed => WorkflowRunPlanner.SuccessPort, WorkflowStepStatus.Failed => WorkflowRunPlanner.ErrorPort, _ => null },
            Error = stepStatus is WorkflowStepStatus.Failed or WorkflowStepStatus.Skipped or WorkflowStepStatus.Cancelled ? Truncate(WorkflowStepError.GetMessage(occurrence.Exception)) : null,
            StartedAt = occurrence.StartTime,
            EndedAt = stepStatus is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed or WorkflowStepStatus.Skipped or WorkflowStepStatus.Cancelled ? occurrence.EndTime ?? now : null,
            WakeAt = stepStatus == WorkflowStepStatus.Delayed ? occurrence.StepScheduledAt : null,
            OccurrenceId = occurrence.Id,
            PublishedAt = publishedAt,
            NodeType = step.NodeType,
        };
    }

    /// <summary>
    /// Locks the step runs of the runs and returns the runs one of whose step runs changed since it was read.
    /// </summary>
    private static async Task<HashSet<Guid>> GetChangedStepRunsAsync(FulowDbContext dbContext, List<WorkflowRun> runs, CancellationToken cancellationToken)
    {
        var runIds = runs.Select(r => r.Id).ToArray();

        if (runIds.Length == 0)
            return [];

        var stamps = await dbContext.Database.SqlQuery<StepRunStamp>($"""SELECT "Id", "RunId", "UpdatedAt" FROM "WorkflowStepRuns" WHERE "RunId" = ANY({runIds}) ORDER BY "Id" FOR NO KEY UPDATE""").ToListAsync(cancellationToken);
        var loaded = runs.SelectMany(r => r.StepRuns).ToDictionary(r => r.Id, r => r.UpdatedAt);

        return [.. stamps.Where(s => !loaded.TryGetValue(s.Id, out var updatedAt) || updatedAt != s.UpdatedAt).Select(s => s.RunId)];
    }

    private sealed class StepRunStamp
    {
        public Guid Id { get; set; }

        public Guid RunId { get; set; }

        public DateTime UpdatedAt { get; set; }
    }

    private static bool IsSameState(WorkflowStepRun a, WorkflowStepRun b)
        => a.StepKey == b.StepKey && a.Attempt == b.Attempt && a.Status == b.Status && a.Port == b.Port && a.Error == b.Error && a.StartedAt == b.StartedAt
           && a.EndedAt == b.EndedAt && a.WakeAt == b.WakeAt && a.OccurrenceId == b.OccurrenceId && a.PublishedAt == b.PublishedAt
           && a.EventName == b.EventName && a.Correlation == b.Correlation && a.Input == b.Input && a.NodeType == b.NodeType && a.ChildRunId == b.ChildRunId && (a.OccurrenceId != null || a.Output == b.Output);

    private static string Truncate(string text) => text?.Length > 4000 ? text[..4000] : text;

    /// <summary>
    /// When a run that this pass worked on is due again; null when it waits for something to happen.
    /// </summary>
    private static DateTime? GetWake(WorkflowRun run, RunPass pass, DateTime now, List<WorkflowRun> runsToUpdate, List<JobOccurrence> occurrencesToUpdate, List<StepDispatch> dispatches)
    {
        if (run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
            return null;

        // Something changed: one more pass finds out whether more can happen now.
        if (runsToUpdate.Contains(run) || occurrencesToUpdate.Exists(o => o.WorkflowRunId == run.Id) || dispatches.Exists(d => d.Run.Id == run.Id))
            return now;

        var wake = pass?.Wake;

        if (run.Workflow?.DeadlineSeconds > 0 && run.DeadlineAlertedAt == null)
        {
            var deadline = (run.ScheduledAt ?? run.CreatedAt).AddSeconds(run.Workflow.DeadlineSeconds.Value + 1);
            wake = wake == null || deadline < wake ? deadline : wake;
        }

        return wake;
    }

    /// <summary>
    /// Tells the clients what changed.
    /// </summary>
    private async Task PublishRunUpdatesAsync(IJobOccurrenceEventPublisher eventPublisher, List<WorkflowRun> runs, List<WorkflowRun> runsToUpdate, List<WorkflowStepRun> stepRuns, CancellationToken cancellationToken)
    {
        var byId = runs.ToDictionary(r => r.Id);

        var updates = runsToUpdate.Distinct().Select(r => new WorkflowRunUpdate(r.Id, r.WorkflowId, r.ProjectId, r.Status, null, null))
                                  .Concat(stepRuns.Where(s => byId.ContainsKey(s.RunId)).Select(s => new WorkflowRunUpdate(s.RunId, byId[s.RunId].WorkflowId, s.ProjectId, byId[s.RunId].Status, s.StepKey, s.Status)))
                                  .ToList();

        try
        {
            await eventPublisher.PublishWorkflowRunUpdatedAsync(updates, _logger, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Debug(ex, "Could not publish workflow run updates");
        }
    }
}
