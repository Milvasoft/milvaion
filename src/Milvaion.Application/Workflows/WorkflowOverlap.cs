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
    /// <param name="groupLimits">Limits of the shared concurrency groups by <see cref="Execution.ConcurrencyRules.GroupScope"/>; a group missing here has no limit.</param>
    /// <param name="groupActiveElsewhere">Active runs of each group that are not in <paramref name="runs"/>: runs of other workflows and jobs of the group.</param>
    /// <returns>Runs that wait for another one to finish, runs that will not start at all, and running runs to cancel so that
    /// a newer run can start (CancelInProgress).</returns>
    public static OverlapDecision Decide(IEnumerable<WorkflowRun> runs,
                                         IReadOnlyDictionary<string, int> groupLimits = null,
                                         IReadOnlyDictionary<string, int> groupActiveElsewhere = null)
    {
        var waiting = new HashSet<Guid>();
        var skipped = new HashSet<Guid>();
        var cancel = new HashSet<Guid>();

        // Runs that may start as far as their own workflow and key go, in the order they are looked at for the groups.
        var starting = new List<(WorkflowRun Run, Workflow Workflow)>();

        foreach (var group in runs.GroupBy(r => (r.WorkflowId, Key: KeyOf(r))))
        {
            var workflow = group.First().Workflow;
            var limit = GetLimit(workflow);
            var running = group.Where(r => r.Status == WorkflowStatus.Running).OrderBy(r => r.StartTime ?? r.CreatedAt).ToList();
            var active = running.Count;

            foreach (var run in group.Where(r => r.Status == WorkflowStatus.Pending).OrderBy(r => r.ScheduledAt ?? r.CreatedAt).ThenBy(r => r.Id))
            {
                if (limit is not int max || active < max)
                {
                    active++;
                    starting.Add((run, workflow));
                    continue;
                }

                switch (workflow.OverlapPolicy)
                {
                    case WorkflowOverlapPolicy.Queue:
                    case WorkflowOverlapPolicy.GroupRoundRobin:
                        waiting.Add(run.Id);
                        break;

                    case WorkflowOverlapPolicy.CancelInProgress:
                        // The oldest running run of the key makes room; the new one starts.
                        var victim = running.FirstOrDefault(r => !cancel.Contains(r.Id));

                        if (victim != null)
                        {
                            cancel.Add(victim.Id);
                            starting.Add((run, workflow));
                        }
                        else
                        {
                            // Only newer pending runs hold the slots: the newest wins, the older pending run goes.
                            skipped.Add(run.Id);
                        }

                        break;

                    default:
                        skipped.Add(run.Id);
                        break;
                }
            }
        }

        if (groupLimits is { Count: > 0 })
            ApplyGroupLimits(runs, starting, groupLimits, groupActiveElsewhere, waiting, skipped);

        return new OverlapDecision(waiting, skipped, cancel);
    }

    /// <summary>
    /// The value of the workflow's concurrency key for a run: stored once the run started, worked out from its input before.
    /// </summary>
    public static string KeyOf(WorkflowRun run)
    {
        if (run.ConcurrencyKey != null)
            return run.ConcurrencyKey;

        return string.IsNullOrWhiteSpace(run.Workflow?.ConcurrencyKey) ? null : Execution.ConcurrencyRules.EvaluateKey(run.Workflow.ConcurrencyKey, run.Input);
    }

    /// <summary>
    /// The group a run of the workflow counts against, or null.
    /// </summary>
    public static string GroupOf(WorkflowRun run) => run.ConcurrencyGroup ?? Execution.ConcurrencyRules.GroupScope(run.ProjectId, run.Workflow?.ConcurrencyGroup);

    private static void ApplyGroupLimits(IEnumerable<WorkflowRun> runs,
                                         List<(WorkflowRun Run, Workflow Workflow)> starting,
                                         IReadOnlyDictionary<string, int> groupLimits,
                                         IReadOnlyDictionary<string, int> groupActiveElsewhere,
                                         HashSet<Guid> waiting,
                                         HashSet<Guid> skipped)
    {
        var active = runs.Where(r => r.Status == WorkflowStatus.Running && GroupOf(r) != null)
                         .GroupBy(GroupOf)
                         .ToDictionary(g => g.Key, g => g.Count() + (groupActiveElsewhere?.GetValueOrDefault(g.Key) ?? 0));

        foreach (var (group, count) in groupActiveElsewhere ?? new Dictionary<string, int>())
            active.TryAdd(group, count);

        var candidates = starting.Where(s => s.Run.Status == WorkflowStatus.Pending && GroupOf(s.Run) is string g && groupLimits.ContainsKey(g)).ToList();

        // Round-robin workflows take turns between their keys; the others go oldest first.
        var ordered = Execution.ConcurrencyRules.ReleaseOrder(candidates,
                                                                  s => $"{s.Run.WorkflowId}:{KeyOf(s.Run)}",
                                                                  s => s.Run.ScheduledAt ?? s.Run.CreatedAt,
                                                                  s => s.Workflow.OverlapPolicy == WorkflowOverlapPolicy.GroupRoundRobin);

        foreach (var (run, workflow) in ordered)
        {
            var group = GroupOf(run);
            var used = active.GetValueOrDefault(group);

            if (used < groupLimits[group])
            {
                active[group] = used + 1;
                continue;
            }

            if (workflow.OverlapPolicy is WorkflowOverlapPolicy.Skip or WorkflowOverlapPolicy.CancelNewest)
                skipped.Add(run.Id);
            else
                waiting.Add(run.Id);
        }
    }

    /// <summary>
    /// Whether a run has missed its deadline and nobody has been told yet.
    /// </summary>
    public static bool HasMissedDeadline(WorkflowRun run, DateTime now)
        => run.Workflow?.DeadlineSeconds > 0 && run.DeadlineAlertedAt == null && now > (run.ScheduledAt ?? run.CreatedAt).AddSeconds(run.Workflow.DeadlineSeconds.Value);
}

/// <summary>
/// What <see cref="WorkflowOverlap.Decide"/> decided.
/// </summary>
/// <param name="Waiting">Runs that wait for another one to finish.</param>
/// <param name="Skipped">Runs that will not start at all.</param>
/// <param name="CancelRunning">Running runs that are cancelled so that a newer run of their key can start.</param>
public sealed record OverlapDecision(HashSet<Guid> Waiting, HashSet<Guid> Skipped, HashSet<Guid> CancelRunning)
{
    /// <summary>
    /// The first two parts, as the decision was before CancelInProgress existed.
    /// </summary>
    public void Deconstruct(out HashSet<Guid> waiting, out HashSet<Guid> skipped)
    {
        waiting = Waiting;
        skipped = Skipped;
    }
}
