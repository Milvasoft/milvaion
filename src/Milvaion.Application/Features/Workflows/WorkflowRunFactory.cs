using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows;

/// <summary>
/// Makes runs.
/// </summary>
public static class WorkflowRunFactory
{
    /// <summary>
    /// A pending run with one pending occurrence per Task step. Nodes that run no job have no occurrence. The run and its
    /// occurrences copy the workflow's project, so a cron trigger from the engine lands there too.
    /// </summary>
    /// <param name="jobs">The jobs of the Task steps, by id: the occurrences carry their name and display name from the
    /// start, so lists show them while they wait.</param>
    public static WorkflowRun Create(Workflow workflow, WorkflowDefinition definition, int version, string reason, DateTime now, IReadOnlyDictionary<Guid, ScheduledJob> jobs = null)
    {
        var run = new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            WorkflowVersion = version,
            CorrelationId = Guid.CreateVersion7(),
            Status = WorkflowStatus.Pending,
            TriggerReason = reason,
            CreatedAt = now,
            NextEvaluationAt = now,
        };

        // WorkflowEngineService picks these up and dispatches them when dependencies are satisfied.
        foreach (var step in definition.Steps.Where(s => s.NodeType == WorkflowNodeType.Task).OrderBy(s => s.Order))
        {
            run.StepOccurrences.Add(new JobOccurrence
            {
                Id = Guid.CreateVersion7(),
                ProjectId = workflow.ProjectId,
                WorkflowRunId = run.Id,
                WorkflowStepId = step.Id,
                JobId = step.JobId!.Value,
                JobName = jobs?.GetValueOrDefault(step.JobId.Value)?.JobNameInWorker,
                JobDisplayName = jobs?.GetValueOrDefault(step.JobId.Value)?.DisplayName,
                CorrelationId = run.CorrelationId,
                StepStatus = WorkflowStepStatus.Pending,
                Status = JobOccurrenceStatus.Queued,
                CreatedAt = now,
            });
        }

        return run;
    }

    /// <summary>
    /// The names of the jobs of the Task steps of a definition, for <see cref="Create"/>.
    /// </summary>
    public static async Task<Dictionary<Guid, ScheduledJob>> GetJobNamesAsync(this IMilvaionRepositoryBase<ScheduledJob> repository, WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        var ids = (definition?.Steps ?? []).Where(s => s.NodeType == WorkflowNodeType.Task && s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();

        if (repository == null || ids.Count == 0)
            return [];

        return (await repository.GetAllAsync(j => ids.Contains(j.Id), projection: j => new ScheduledJob { Id = j.Id, JobNameInWorker = j.JobNameInWorker, DisplayName = j.DisplayName }, cancellationToken: cancellationToken))
               .ToDictionary(j => j.Id);
    }

    /// <summary>
    /// Why a run cannot start now, or null when it can. The engine decides again when the run is due.
    /// </summary>
    public static async Task<string> CheckOverlapAsync(this IMilvaionRepositoryBase<WorkflowRun> repository, Workflow workflow, DateTime now, CancellationToken cancellationToken)
    {
        if (workflow.OverlapPolicy != WorkflowOverlapPolicy.Skip)
            return null;

        // The runs of the steps a ForEach or TryCatch holds are part of the run that started them.
        var active = await repository.GetCountAsync(r => r.WorkflowId == workflow.Id && !(r.ParentRunId != null && r.TestDefinition != null) && (r.Status == WorkflowStatus.Running || (r.Status == WorkflowStatus.Pending && (r.ScheduledAt == null || r.ScheduledAt <= now))), cancellationToken: cancellationToken);

        return active >= Application.Workflows.WorkflowOverlap.GetLimit(workflow) ? $"The workflow already has {active} active run(s), and its overlap policy is Skip." : null;
    }

    /// <summary>
    /// Steps of a rerun that keep what they did in the run it repeats.
    /// </summary>
    /// <param name="definition">Definition the rerun executes.</param>
    /// <param name="occurrences">Occurrences of the finished run by step.</param>
    /// <param name="fromStepId">Step to start again from.</param>
    /// <param name="nodes">Step runs (iteration 0) of the finished run by step, for the nodes that run no job. A node
    /// without one is run again.</param>
    /// <param name="previous">Definition the finished run executed. A node whose configuration changed since is run again.
    /// Null when it is <paramref name="definition"/>.</param>
    /// <returns>Completed and skipped steps and nodes that depend neither on that step nor on one that has to run: one that
    /// did not complete or skip in the finished run, or that changed. A skipped node is not copied, only kept from running
    /// again; the engine works out again that it is skipped.</returns>
    public static HashSet<Guid> GetKeptSteps(WorkflowDefinition definition,
                                             IReadOnlyDictionary<Guid, JobOccurrence> occurrences,
                                             Guid fromStepId,
                                             IReadOnlyDictionary<Guid, WorkflowStepRun> nodes = null,
                                             WorkflowDefinition previous = null)
    {
        var before = previous?.Steps?.ToDictionary(s => s.Id);

        var kept = definition.Steps.Where(IsDone).Select(s => s.Id).ToHashSet();

        // Everything after a step that runs again runs again: a step skipped because one before it failed is not skipped
        // any more once that one completes.
        var targets = definition.Edges.ToLookup(e => e.SourceStepId, e => e.TargetStepId);
        var queue = new Queue<Guid>(definition.Steps.Select(s => s.Id).Where(id => !kept.Contains(id)).Append(fromStepId));
        var seen = new HashSet<Guid>();

        while (queue.TryDequeue(out var id))
        {
            if (!seen.Add(id))
                continue;

            kept.Remove(id);

            foreach (var target in targets[id])
                queue.Enqueue(target);
        }

        return kept;

        bool IsDone(WorkflowStepDefinition step)
        {
            // A step with another job is another step.
            if (step.NodeType == WorkflowNodeType.Task)
                return occurrences.TryGetValue(step.Id, out var o) && o.JobId == step.JobId && o.StepStatus is WorkflowStepStatus.Completed or WorkflowStepStatus.Skipped
                       && (before == null || before.GetValueOrDefault(step.Id)?.Disabled == step.Disabled);

            if (nodes == null || !nodes.TryGetValue(step.Id, out var node) || node.NodeType != step.NodeType || node.Status is not (WorkflowStepStatus.Completed or WorkflowStepStatus.Skipped))
                return false;

            // A node does what its configuration says, so a node whose configuration changed is another node.
            return before == null || (before.TryGetValue(step.Id, out var old) && old.NodeType == step.NodeType && old.Disabled == step.Disabled
                                      && JsonNode.DeepEquals(old.Config, step.Config) && JsonNode.DeepEquals(old.Input, step.Input));
        }
    }

    /// <summary>
    /// Copies of what a kept node of a finished run recorded (the node and, for a ForEach or an Agent, its items or
    /// turns), for the rerun, so that the engine finds it done and does not run it again: an approval is not asked
    /// again, an event not waited for again, a sub-workflow not started again.
    /// </summary>
    /// <param name="run">The rerun.</param>
    /// <param name="stepRuns">Step runs of the node in the finished run, with their outputs and inputs read from the
    /// payload store.</param>
    public static List<WorkflowStepRun> CopyNode(WorkflowRun run, IEnumerable<WorkflowStepRun> stepRuns)
        => [.. stepRuns.Select(s => new WorkflowStepRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = run.ProjectId,
            RunId = run.Id,
            StepId = s.StepId,
            StepKey = s.StepKey,
            NodeType = s.NodeType,
            Iteration = s.Iteration,
            Attempt = s.Attempt,
            Status = s.Status,
            Port = s.Port,
            Input = s.Input,
            Output = s.Output,
            Error = s.Error,
            StartedAt = s.StartedAt,
            EndedAt = s.EndedAt,
            EventName = s.EventName,
            Correlation = s.Correlation,
            ChildRunId = s.ChildRunId,
            CreationDate = run.CreatedAt,
            UpdatedAt = run.CreatedAt,
        })];
}
