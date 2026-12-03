using Cronos;
using Milvasoft.BulkExtensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Utils.Scheduling;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.BackgroundServices.Base;
using Milvaion.Infrastructure.Persistence;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Redis;
using Milvaion.Infrastructure.Telemetry;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Background service that orchestrates workflow (DAG) execution.
/// Polls for pending/running workflow runs and dispatches ready steps.
/// </summary>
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
    private const string _engineLockName = "workflow_engine";
    private static readonly TimeSpan _engineLockTtl = TimeSpan.FromSeconds(30);

    // Repairs of a step occurrence's binding or step status. Written without the Completed guard: the occurrences that
    // need them are usually Completed, and these columns are derived from the row's own final status.
    private static readonly List<string> _stepOccurrenceRepairProps = [nameof(JobOccurrence.WorkflowStepId), nameof(JobOccurrence.StepStatus)];
    private static readonly List<string> _workflowRunUpdateProps = [nameof(WorkflowRun.Status), nameof(WorkflowRun.StartTime), nameof(WorkflowRun.EndTime), nameof(WorkflowRun.DurationMs), nameof(WorkflowRun.Error)];
    private static readonly List<string> _stepOccurrenceUpdateProps = [nameof(JobOccurrence.StepStatus), nameof(JobOccurrence.StepRetryCount), nameof(JobOccurrence.StepScheduledAt), nameof(JobOccurrence.RetryAfter), nameof(JobOccurrence.StepRetryAfterCount), nameof(JobOccurrence.Exception), nameof(JobOccurrence.Result), nameof(JobOccurrence.Status), nameof(JobOccurrence.EndTime), nameof(JobOccurrence.DurationMs), nameof(JobOccurrence.JobName)];
    private static readonly List<string> _stepOccurrenceDispatchProps = [nameof(JobOccurrence.Status), nameof(JobOccurrence.StepStatus), nameof(JobOccurrence.LastHeartbeat), nameof(JobOccurrence.EndTime), nameof(JobOccurrence.DurationMs), nameof(JobOccurrence.JobName), nameof(JobOccurrence.ZombieTimeoutMinutes), nameof(JobOccurrence.JobVersion), nameof(JobOccurrence.ExecutionTimeoutSeconds)];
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
                var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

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
        _logger.Information("Workflow engine polling started. Interval: {Interval}s", _options.PollingIntervalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            using var _ = _metrics.MeasureDuration(ServiceName);

            try
            {
                // One instance per pass: there is no claim on a pending step, so two engines would both publish it.
                await _serviceProvider.GetRequiredService<ILockService>().RunExclusiveAsync(_engineLockName, _instanceId, _engineLockTtl, async ct =>
                {
                    await CheckCronWorkflowsAsync(ct);
                    await ProcessWorkflowRunsAsync(ct);
                }, _logger, stoppingToken);

                _metrics.RecordServiceIteration(ServiceName);
            }
            catch (OperationCanceledException)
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

            await Task.Delay(TimeSpan.FromSeconds(_options.PollingIntervalSeconds), stoppingToken);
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
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var projectContext = scope.ServiceProvider.GetRequiredService<IProjectContext>();

        var now = DateTime.UtcNow;

        var cronWorkflows = await dbContext.Workflows.AsNoTracking()
                                                     .Where(w => w.IsActive && w.CronExpression != null)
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
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = DateTime.UtcNow;

        // A run triggered for later (ScheduledAt) stays Pending, and out of this pass, until its time comes.
        var activeRuns = await dbContext.WorkflowRuns.AsNoTracking()
                                        .Include(r => r.StepOccurrences)
                                        .Include(r => r.Workflow)
                                        .Where(r => (r.Status == WorkflowStatus.Pending && (r.ScheduledAt == null || r.ScheduledAt <= now)) || r.Status == WorkflowStatus.Running)
                                        .ToListAsync(cancellationToken);

        // What each execution counts as on the dashboard before this pass. It is counted once, when it is first
        // dispatched; a rerun moves it from its outcome back to Queued instead of counting it again.
        var countedBefore = activeRuns.SelectMany(r => r.StepOccurrences)
                                      .DistinctBy(o => o.Id)
                                      .ToDictionary(o => o.Id, o => new CountedStatus(o.Status, o.StepRetryCount + o.StepRetryAfterCount > 0));

        if (activeRuns.IsNullOrEmpty())
            return 0;

        _logger.Debug("Processing {Count} active workflow runs", activeRuns.Count);

        // Process all runs in memory — collect all changes without touching the DB
        var runsToUpdate = new List<WorkflowRun>();
        var occurrencesToUpdate = new List<JobOccurrence>();
        var pendingDispatches = new List<(WorkflowRun Run, JobOccurrence Occurrence, WorkflowStepDefinition StepDef)>();
        var runningOccurrencesToCancel = new List<JobOccurrence>();
        var repairedOccurrences = new List<JobOccurrence>();

        var (waitingRuns, skippedRuns) = WorkflowOverlap.Decide(activeRuns);

        foreach (var run in activeRuns)
        {
            // Waits for another run of the workflow to finish.
            if (waitingRuns.Contains(run.Id))
                continue;

            if (skippedRuns.Contains(run.Id))
            {
                CancelRun(run, now, $"Skipped: {WorkflowOverlap.GetLimit(run.Workflow)} run(s) of the workflow were still active.", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
                continue;
            }

            var marks = (Runs: runsToUpdate.Count, Occurrences: occurrencesToUpdate.Count, Dispatches: pendingDispatches.Count, Cancels: runningOccurrencesToCancel.Count);

            try
            {
                DetectRunChanges(run, now, runsToUpdate, occurrencesToUpdate, pendingDispatches, runningOccurrencesToCancel, repairedOccurrences);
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
        occurrencesToUpdate = [.. occurrencesToUpdate.Distinct()];

        // Load all jobs needed for dispatch and for naming non-dispatched occurrences (skipped, cancelled, delayed)
        var jobIds = pendingDispatches.Where(d => d.StepDef.JobId.HasValue)
                                      .Select(d => d.StepDef.JobId!.Value)
                                      .Concat(occurrencesToUpdate.Where(o => string.IsNullOrWhiteSpace(o.JobName) && o.WorkflowStepId.HasValue && o.JobId != Guid.Empty)
                                                                 .Select(o => o.JobId))
                                      .Distinct()
                                      .ToList();

        var jobsById = jobIds.Count > 0 ? await dbContext.ScheduledJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, cancellationToken) : [];

        // Populate JobName for occurrences that were never dispatched (skipped, cancelled, delayed)
        foreach (var occ in occurrencesToUpdate.Where(o => string.IsNullOrWhiteSpace(o.JobName) && o.WorkflowStepId.HasValue))
        {
            if (jobsById.TryGetValue(occ.JobId, out var nameJob))
                occ.JobName = nameJob.JobNameInWorker;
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

            // Merge priority (lowest to highest):
            // 1. job.JobData (design-time base)
            // 2. stepDef.Input (per-step, with expressions)
            // 3. run.StepJobData[stepId] (run-time per-step data)
            string jobData;

            try
            {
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

        // A deadline is missed once, whatever becomes of the run.
        var overdueRuns = activeRuns.Where(r => !finishedRunIds.Contains(r.Id) && !skippedRuns.Contains(r.Id) && WorkflowOverlap.HasMissedDeadline(r, now)).ToList();
        var overdueRunIds = overdueRuns.ConvertAll(r => r.Id);

        if (overdueRuns.Count + repairedOccurrences.Count + runsToUpdate.Count + occurrencesToUpdate.Count + validDispatches.Count == 0)
            return activeRuns.Count;

        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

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

            await transaction.CommitAsync(ct);
        }, cancellationToken);

        foreach (var run in overdueRuns)
            SendDeadlineAlert(scope.ServiceProvider.GetService<IAlertNotifier>(), run);

        // Steps retried after a delay are Queued again now; those dispatched in this pass are counted below.
        var dispatchedIds = dispatches.Select(d => d.Occurrence.Id).ToHashSet();

        MoveCounters(occurrencesToUpdate.Where(o => !dispatchedIds.Contains(o.Id) && o.Status == JobOccurrenceStatus.Queued
                                                    && countedBefore.TryGetValue(o.Id, out var before) && before.Status != JobOccurrenceStatus.Queued)
                                        .Select(o => (countedBefore[o.Id].Status, JobOccurrenceStatus.Queued))
                                        .ToList());

        if (dispatches.Count > 0)
        {
            var eventPublisher = scope.ServiceProvider.GetService<IJobOccurrenceEventPublisher>();
            await PublishStepsAsync(dbContext, eventPublisher, dispatches, countedBefore, cancellationToken);
        }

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

        return activeRuns.Count; // Return count for adaptive polling
    }

    /// <summary>
    /// Processes a single workflow run in memory: mutates run/step state and populates change lists.
    /// No database calls — all persistence is batched at the caller level.
    /// </summary>
    private void DetectRunChanges(WorkflowRun run,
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
        if (run.Status == WorkflowStatus.Pending)
        {
            run.Status = WorkflowStatus.Running;
            run.StartTime = now;
            runsToUpdate.Add(run);
        }

        // Check for timeout
        if (run.Workflow?.TimeoutSeconds > 0 && run.StartTime.HasValue && (now - run.StartTime.Value).TotalSeconds > run.Workflow.TimeoutSeconds)
        {
            CancelRun(run, now, "Workflow timed out", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
            return;
        }

        var (stepDefinitions, workflowEdges) = ResolveRunDefinition(run);

        if (!BindStepOccurrences(run, stepDefinitions, repairedOccurrences, out var bindingError))
        {
            FailRun(run, now, bindingError, runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
            return;
        }

        ReconcileStepStatuses(run, repairedOccurrences);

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

        var plan = WorkflowRunPlanner.Plan(run.Id, run.StartTime, stepDefinitions, workflowEdges, GetTaskStates(run), now, run.Input);

        // Failures nobody handles: steps without an edge from their error port, and nodes that could not be evaluated.
        // Node state is not stored, so it is worked out again on every pass.
        var failedOccs = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Failed && !plan.HandledFailures.Contains(o.WorkflowStepId!.Value)).ToList();
        var nodeErrors = plan.Nodes.Values.Where(n => n.Status == WorkflowStepStatus.Failed).Select(n => n.Error).ToList();

        if (failureStrategy == WorkflowFailureStrategy.StopOnFirstFailure && (failedOccs.Count > 0 || nodeErrors.Count > 0))
        {
            var reason = failedOccs.Count > 0
                ? $"Step(s) failed: {string.Join(", ", failedOccs.Select(o => stepDefinitions.GetValueOrDefault(o.WorkflowStepId!.Value)?.StepName ?? o.WorkflowStepId.ToString()))}"
                : string.Join(' ', nodeErrors);

            FailRun(run, now, reason, runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
            return;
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
        var allVirtualNodesComplete = plan.Nodes.Values.All(n => n.Status != WorkflowStepStatus.Pending);

        if (allTasksComplete && allVirtualNodesComplete)
        {
            var hasFailures = failedOccs.Count > 0 || nodeErrors.Count > 0;
            var hasSkipped = run.StepOccurrences.Any(o => o.StepStatus == WorkflowStepStatus.Skipped);
            var hasCompleted = run.StepOccurrences.Any(o => o.StepStatus == WorkflowStepStatus.Completed);

            // Failures with no completions → Failed; failures alongside completions/skips → PartiallyCompleted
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
            return;
        }

        // Nothing is running or waiting for its time, nothing was dispatched or changed in this pass, and the run is
        // not finished: the remaining steps wait on steps that will never complete (cancelled outside the run, for
        // example). Without this the run would stay Running until its timeout, or for ever without one.
        var inFlight = plan.WaitingUntil != null || run.StepOccurrences.Any(o => o.StepStatus is WorkflowStepStatus.Running or WorkflowStepStatus.Delayed);

        if (!inFlight && occurrencesToUpdate.Count == occurrenceChangesBefore && pendingDispatches.Count == dispatchesBefore)
        {
            var blocked = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Pending)
                                             .Select(o => stepDefinitions.GetValueOrDefault(o.WorkflowStepId!.Value)?.StepName ?? o.WorkflowStepId.ToString());

            FailRun(run, now, $"No step can run any more. Waiting for steps that will not complete: {string.Join(", ", blocked)}", runsToUpdate, occurrencesToUpdate, runningOccurrencesToCancel);
        }
    }

    /// <summary>
    /// The step graph the run was started with. A run keeps the version of the workflow it was triggered on; when the
    /// workflow has been edited since, that version is in <see cref="Workflow.Versions"/>.
    /// </summary>
    internal static (Dictionary<Guid, WorkflowStepDefinition> Steps, List<WorkflowEdgeDefinition> Edges) ResolveRunDefinition(WorkflowRun run)
    {
        var workflow = run.Workflow;

        if (workflow == null)
            return ([], []);

        var definition = WorkflowVersioning.GetRunDefinition(workflow, run.WorkflowVersion);

        return (definition?.Steps?.ToDictionary(s => s.Id) ?? [], definition?.Edges ?? []);
    }

    /// <summary>
    /// What expressions of the run can read.
    /// </summary>
    private static WorkflowExpressionContext CreateExpressionContext(WorkflowRun run, (Dictionary<Guid, WorkflowStepDefinition> Steps, List<WorkflowEdgeDefinition> Edges) definition, DateTime now)
    {
        var tasks = GetTaskStates(run);
        var plan = WorkflowRunPlanner.Plan(run.Id, run.StartTime, definition.Steps, definition.Edges, tasks, now, run.Input);

        return WorkflowRunPlanner.CreateContext(run.Id, run.StartTime, definition.Steps, tasks, id => plan.Nodes.GetValueOrDefault(id)?.Status, run.Input);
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
    private static async Task<List<StepDispatch>> SaveDispatchesAsync(MilvaionDbContext dbContext, List<StepDispatch> dispatches, CancellationToken cancellationToken)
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
    private async Task PublishStepsAsync(MilvaionDbContext dbContext, IJobOccurrenceEventPublisher eventPublisher, List<StepDispatch> dispatches, IReadOnlyDictionary<Guid, CountedStatus> countedBefore, CancellationToken cancellationToken)
    {
        var failedOccurrences = new List<JobOccurrence>();
        var succeededOccurrences = new List<JobOccurrence>();

        for (var i = 0; i < dispatches.Count; i++)
        {
            var (run, occ, stepDef, job, jobData) = dispatches[i];

            var jobForDispatch = CreateDispatchJob(job, occ, jobData, stepDef.Policy);

            bool published;
            var failureMessage = WorkflowStepRetry.PublishFailedError;

            try
            {
                published = await _rabbitMQPublisher.PublishJobAsync(jobForDispatch, occ.Id, cancellationToken);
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
            if (eventPublisher != null)
                await eventPublisher.PublishOccurrenceCreatedAsync(succeededOccurrences, _logger, cancellationToken);
        }
    }

    /// <summary>
    /// The job as it is published for a step.
    /// </summary>
    internal static ScheduledJob CreateDispatchJob(ScheduledJob job, JobOccurrence occurrence, string jobData, WorkflowStepPolicy policy = null) => new()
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
        // With a policy the engine owns the retries.
        MaxWorkerRetries = policy == null ? null : 0,
        // The occurrence keeps its id in a retry, so this tells the dispatches apart.
        Attempt = occurrence.StepAttempt,
        Version = job.Version,
        DisplayName = job.DisplayName,
        CreatorUserName = "WorkflowEngine",
    };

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
}
