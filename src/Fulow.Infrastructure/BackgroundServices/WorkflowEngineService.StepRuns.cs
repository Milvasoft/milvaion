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
/// The step rows of a run, their payloads and the key-value steps.
/// </content>
public partial class WorkflowEngineService
{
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
}
