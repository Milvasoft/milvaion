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

        var active = await repository.GetCountAsync(r => r.WorkflowId == workflow.Id && (r.Status == WorkflowStatus.Running || (r.Status == WorkflowStatus.Pending && (r.ScheduledAt == null || r.ScheduledAt <= now))), cancellationToken: cancellationToken);

        return active >= Application.Workflows.WorkflowOverlap.GetLimit(workflow) ? $"The workflow already has {active} active run(s), and its overlap policy is Skip." : null;
    }

    /// <summary>
    /// Steps of a rerun that keep what they did in the run it repeats.
    /// </summary>
    /// <param name="definition">Definition the rerun executes.</param>
    /// <param name="occurrences">Occurrences of the finished run by step.</param>
    /// <param name="fromStepId">Step to start again from.</param>
    /// <returns>Completed and skipped steps that depend neither on that step nor on a step that has to run.</returns>
    public static HashSet<Guid> GetKeptSteps(WorkflowDefinition definition, IReadOnlyDictionary<Guid, JobOccurrence> occurrences, Guid fromStepId)
    {
        var tasks = definition.Steps.Where(s => s.NodeType == WorkflowNodeType.Task).ToList();

        // A step with another job is another step.
        var kept = tasks.Where(s => occurrences.TryGetValue(s.Id, out var o) && o.JobId == s.JobId && o.StepStatus is WorkflowStepStatus.Completed or WorkflowStepStatus.Skipped)
                        .Select(s => s.Id)
                        .ToHashSet();

        var targets = definition.Edges.ToLookup(e => e.SourceStepId, e => e.TargetStepId);
        var queue = new Queue<Guid>(tasks.Select(s => s.Id).Where(id => !kept.Contains(id)).Append(fromStepId));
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
    }
}
