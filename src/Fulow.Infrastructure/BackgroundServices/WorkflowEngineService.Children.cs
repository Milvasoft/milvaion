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
/// Child runs: sub-workflows and the items of loops.
/// </content>
public partial class WorkflowEngineService
{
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
    /// The outcome of a waiting ForEach whose items have all ended, which it takes now, so what follows it is planned in
    /// this pass. Null for any other step run.
    /// </summary>
    private static WorkflowNodeOutcome SettleForEach(WorkflowRun run, WorkflowStepRun head)
        => head is { Iteration: 0, NodeType: WorkflowNodeType.ForEach, Status: WorkflowStepStatus.Running } && WorkflowForEach.Read(head.Input) is { } request
            ? WorkflowForEach.Settle(request, [.. run.StepRuns.Where(s => s.StepId == head.StepId && s.Iteration > 0)])
            : null;
}
