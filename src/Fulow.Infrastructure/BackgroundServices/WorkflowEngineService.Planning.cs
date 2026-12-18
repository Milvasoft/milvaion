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
/// What a pass does with one run: its definition, the state of its steps and the plan.
/// </content>
public partial class WorkflowEngineService
{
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
}
