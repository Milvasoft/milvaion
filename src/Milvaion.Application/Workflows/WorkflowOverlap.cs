namespace Milvaion.Application.Workflows;

/// <summary>
/// How many runs of a workflow may be active at once.
/// </summary>
public static class WorkflowOverlap
{
    /// <summary>
    /// Most runs of a workflow that may be active at once; null for any number.
    /// </summary>
    public static int? GetLimit(Workflow workflow) => workflow == null || workflow.OverlapPolicy == WorkflowOverlapPolicy.Allow ? null : workflow.MaxConcurrentRuns ?? 1;

    /// <summary>
    /// Whether the settings fit together.
    /// </summary>
    public static bool IsValid(WorkflowOverlapPolicy policy, int? maxConcurrentRuns) => maxConcurrentRuns == null || (maxConcurrentRuns >= 1 && policy != WorkflowOverlapPolicy.Allow);

    /// <summary>
    /// Decides which due runs do not start now.
    /// </summary>
    /// <param name="runs">Running runs and pending runs that are due, of any workflows, with their workflow.</param>
    /// <returns>Runs that wait for another one to finish, and runs that will not start at all.</returns>
    public static (HashSet<Guid> Waiting, HashSet<Guid> Skipped) Decide(IEnumerable<WorkflowRun> runs)
    {
        var waiting = new HashSet<Guid>();
        var skipped = new HashSet<Guid>();

        foreach (var group in runs.GroupBy(r => r.WorkflowId))
        {
            var workflow = group.First().Workflow;

            if (GetLimit(workflow) is not int limit)
                continue;

            var active = group.Count(r => r.Status == WorkflowStatus.Running);

            foreach (var run in group.Where(r => r.Status == WorkflowStatus.Pending).OrderBy(r => r.ScheduledAt ?? r.CreatedAt).ThenBy(r => r.Id))
            {
                if (active < limit)
                    active++;
                else
                    (workflow.OverlapPolicy == WorkflowOverlapPolicy.Queue ? waiting : skipped).Add(run.Id);
            }
        }

        return (waiting, skipped);
    }

    /// <summary>
    /// Whether a run has missed its deadline and nobody has been told yet.
    /// </summary>
    public static bool HasMissedDeadline(WorkflowRun run, DateTime now)
        => run.Workflow?.DeadlineSeconds > 0 && run.DeadlineAlertedAt == null && now > (run.ScheduledAt ?? run.CreatedAt).AddSeconds(run.Workflow.DeadlineSeconds.Value);
}
