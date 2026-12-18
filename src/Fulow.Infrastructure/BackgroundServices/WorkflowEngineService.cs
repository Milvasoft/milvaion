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
public partial class WorkflowEngineService(IServiceProvider serviceProvider,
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

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.Information("Workflow engine service stopping...");

        await base.StopAsync(cancellationToken);

        _logger.Information("Workflow engine service stopped.");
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
    /// Deepest nesting of runs started by steps.
    /// </summary>
    public const int MaxRunDepth = 5;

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
