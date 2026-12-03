using Milvaion.Application.Workflows;

namespace Milvaion.Application.Features.Workflows;

/// <summary>
/// Nodes of a run that have no job, and so no occurrence.
/// </summary>
public static class WorkflowRunNodes
{
    /// <summary>
    /// Where the Condition, Switch, Merge and Delay nodes of a run stand. Empty before the run has started.
    /// </summary>
    public static IReadOnlyDictionary<Guid, WorkflowNodeOutcome> Get(WorkflowRun run, WorkflowDefinition definition, IEnumerable<JobOccurrence> occurrences)
    {
        if (definition?.Steps == null || run.StartTime == null)
            return new Dictionary<Guid, WorkflowNodeOutcome>();

        var tasks = occurrences.Where(o => o.WorkflowStepId.HasValue)
                               .GroupBy(o => o.WorkflowStepId.Value)
                               .ToDictionary(g => g.Key, g => WorkflowTaskState.From(g.OrderBy(o => o.CreatedAt).Last()));

        var nodes = WorkflowRunPlanner.Plan(run.Id, run.StartTime, definition.Steps.DistinctBy(s => s.Id).ToDictionary(s => s.Id), definition.Edges, tasks, run.EndTime ?? DateTime.UtcNow, run.Input).Nodes;

        if (run.EndTime == null)
            return nodes;

        // What a finished run has not reached is not reached any more.
        return nodes.ToDictionary(n => n.Key, n => n.Value.Status != WorkflowStepStatus.Pending ? n.Value : new WorkflowNodeOutcome(run.Status == WorkflowStatus.Cancelled ? WorkflowStepStatus.Cancelled : WorkflowStepStatus.Skipped));
    }
}
