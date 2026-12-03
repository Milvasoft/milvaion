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
    /// <param name="run">The run.</param>
    /// <param name="definition">Its version of the workflow.</param>
    /// <param name="occurrences">Occurrences of its Task steps.</param>
    /// <param name="stepRuns">Its recorded step runs. Outcomes the engine recorded are kept as they are.</param>
    public static IReadOnlyDictionary<Guid, WorkflowNodeOutcome> Get(WorkflowRun run, WorkflowDefinition definition, IEnumerable<JobOccurrence> occurrences, IEnumerable<WorkflowStepRun> stepRuns = null)
    {
        if (definition?.Steps == null || run.StartTime == null)
            return new Dictionary<Guid, WorkflowNodeOutcome>();

        var tasks = occurrences.Where(o => o.WorkflowStepId.HasValue)
                               .GroupBy(o => o.WorkflowStepId.Value)
                               .ToDictionary(g => g.Key, g => WorkflowTaskState.From(g.OrderBy(o => o.CreatedAt).Last()));

        var nodes = WorkflowRunPlanner.Plan(run.Id, run.StartTime, definition.Steps.DistinctBy(s => s.Id).ToDictionary(s => s.Id), definition.Edges, tasks, run.EndTime ?? DateTime.UtcNow, run.Input, GetRecorded(stepRuns)).Nodes;

        if (run.EndTime == null)
            return nodes;

        // What a finished run has not reached is not reached any more.
        // The recorded state of a waiting node is what it waits for; the planner only knows that it waits.
        return nodes.ToDictionary(n => n.Key, n => n.Value.IsFinal ? n.Value : new WorkflowNodeOutcome(run.Status == WorkflowStatus.Cancelled ? WorkflowStepStatus.Cancelled : WorkflowStepStatus.Skipped));
    }

    /// <summary>
    /// Recorded outcomes of the nodes without a job.
    /// </summary>
    public static Dictionary<Guid, WorkflowNodeOutcome> GetRecorded(IEnumerable<WorkflowStepRun> stepRuns)
        => (stepRuns ?? []).Where(r => r.Iteration == 0 && r.OccurrenceId == null)
                           .DistinctBy(r => r.StepId)
                           .ToDictionary(r => r.StepId, r => new WorkflowNodeOutcome(r.Status, r.Port, r.EndedAt, Error: r.Error, Result: r.Output));
}
