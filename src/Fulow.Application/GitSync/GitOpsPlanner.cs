using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Fulow.Application.GitSync;

/// <summary>
/// What a pull does with an item.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitSyncAction
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>Creates the item from its file.</summary>
    Create,

    /// <summary>Updates the item from its file.</summary>
    Update,

    /// <summary>Deletes the item: its file was removed from the repository.</summary>
    Delete,
}

/// <summary>
/// How an item differs between the repository and Fulow, measured from the last sync.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitSyncChange
{
    /// <summary>The same on both sides.</summary>
    Unchanged,

    /// <summary>Changed in the repository only.</summary>
    ChangedInRepository,

    /// <summary>Changed in Fulow only; the next push takes it to the repository.</summary>
    ChangedInFulow,

    /// <summary>Changed on both sides, or different on both sides before the first sync.</summary>
    ChangedInBoth,

    /// <summary>New in the repository.</summary>
    AddedInRepository,

    /// <summary>New in Fulow; the next push adds its file.</summary>
    AddedInFulow,

    /// <summary>Its file was removed from the repository.</summary>
    DeletedInRepository,

    /// <summary>Deleted in Fulow; the next push removes its file.</summary>
    DeletedInFulow,

    /// <summary>Deleted on one side and changed on the other.</summary>
    DeletedAndChanged,
}

/// <summary>
/// One item of a pull plan.
/// </summary>
public sealed class GitSyncPlanItem
{
    /// <summary><c>job:&lt;id&gt;</c>, <c>workflow:&lt;id&gt;</c> or <c>calendar:&lt;id&gt;</c>.</summary>
    public string Key { get; init; }

    /// <summary>Kind.</summary>
    public GitItemKind Kind { get; init; }

    /// <summary>Id.</summary>
    public Guid Id { get; init; }

    /// <summary>Name, as in the repository when it is there.</summary>
    public string Name { get; init; }

    /// <summary>Path of its file in the sync folder; null when the repository has none.</summary>
    public string Path { get; init; }

    /// <summary>How it differs.</summary>
    public GitSyncChange Change { get; init; }

    /// <summary>What the pull does with it when selected.</summary>
    public GitSyncAction Action { get; set; }

    /// <summary>Whether it changed on both sides. The conflict policy decides; with Manual it is applied only when chosen.</summary>
    public bool Conflict { get; init; }

    /// <summary>Whether applying the plan without a choice applies it.</summary>
    public bool Selected { get; set; }

    /// <summary>Top-level fields that differ between the file and Fulow.</summary>
    public List<string> ChangedFields { get; init; } = [];

    /// <summary>Why it is as it is, when that needs saying.</summary>
    public string Note { get; set; }

    /// <summary>Hash of the file; null when there is none.</summary>
    [JsonIgnore]
    public string RepositoryHash { get; init; }

    /// <summary>The spec read from the file; null when there is none.</summary>
    [JsonIgnore]
    public object Spec { get; init; }
}

/// <summary>
/// Counts of a pull plan.
/// </summary>
public sealed class GitSyncPlanSummary
{
    /// <summary>Items a pull creates.</summary>
    public int Creates { get; init; }

    /// <summary>Items a pull updates.</summary>
    public int Updates { get; init; }

    /// <summary>Items a pull deletes.</summary>
    public int Deletes { get; init; }

    /// <summary>Items changed on both sides.</summary>
    public int Conflicts { get; init; }

    /// <summary>Items the same on both sides.</summary>
    public int Unchanged { get; init; }

    /// <summary>Items changed in Fulow only: the next push takes them to the repository.</summary>
    public int PendingPush { get; init; }
}

/// <summary>
/// What a pull would do.
/// </summary>
public sealed class GitSyncPlan
{
    /// <summary>The commit the plan was made from. Applying checks that the branch is still there.</summary>
    public string Commit { get; set; }

    /// <summary>The items that differ, then the unchanged ones.</summary>
    public List<GitSyncPlanItem> Items { get; init; } = [];

    /// <summary>Files that could not be read.</summary>
    public List<string> Errors { get; init; } = [];

    /// <summary>Counts.</summary>
    public GitSyncPlanSummary Summary { get; set; }

    /// <summary>The policy the plan was made with.</summary>
    public GitConflictPolicy ConflictPolicy { get; init; }

    /// <summary>Whether deletes were allowed.</summary>
    public bool AllowDeletes { get; init; }
}

/// <summary>
/// Plans a pull: compares the repository, the project and the state of the last sync, item by item.
/// </summary>
/// <remarks>
/// <para>With the hash an item had at the last sync (the base), a difference is placed on a side: the side whose hash
/// moved from the base changed it. When both moved it is a conflict, settled by the policy: the repository wins (the
/// item is updated), Fulow wins (it is left for the next push) or Manual (it is listed, not selected).</para>
/// <para>Before the first sync there is no base: an item on both sides that differs is a conflict.</para>
/// </remarks>
public static class GitOpsPlanner
{
    /// <summary>
    /// The plan.
    /// </summary>
    public static GitSyncPlan Plan(GitOpsSnapshot repository, GitOpsSnapshot project, IReadOnlyDictionary<string, string> baseState, GitConflictPolicy policy, bool allowDeletes)
    {
        baseState ??= new Dictionary<string, string>();

        var plan = new GitSyncPlan { ConflictPolicy = policy, AllowDeletes = allowDeletes, Errors = [.. repository.Errors] };
        var keys = repository.Items.Keys.Union(project.Items.Keys, StringComparer.Ordinal).ToList();

        foreach (var key in keys)
        {
            var file = repository.Items.GetValueOrDefault(key);
            var current = project.Items.GetValueOrDefault(key);
            var known = baseState.GetValueOrDefault(key);

            plan.Items.Add(PlanItem(key, file, current, known, policy, allowDeletes));
        }

        CheckReferences(plan, repository, project);

        plan.Items.Sort((a, b) =>
        {
            var byChange = (a.Change == GitSyncChange.Unchanged).CompareTo(b.Change == GitSyncChange.Unchanged);

            if (byChange != 0)
                return byChange;

            var byKind = a.Kind.CompareTo(b.Kind);

            return byKind != 0 ? byKind : string.Compare(a.Name, b.Name, StringComparison.Ordinal);
        });

        plan.Summary = Summarize(plan.Items);

        return plan;
    }

    /// <summary>
    /// Counts of the items.
    /// </summary>
    public static GitSyncPlanSummary Summarize(IReadOnlyCollection<GitSyncPlanItem> items) => new()
    {
        Creates = items.Count(i => i.Selected && i.Action == GitSyncAction.Create),
        Updates = items.Count(i => i.Selected && i.Action == GitSyncAction.Update),
        Deletes = items.Count(i => i.Selected && i.Action == GitSyncAction.Delete),
        Conflicts = items.Count(i => i.Conflict),
        Unchanged = items.Count(i => i.Change == GitSyncChange.Unchanged),
        PendingPush = items.Count(i => i.Change is GitSyncChange.ChangedInFulow or GitSyncChange.AddedInFulow or GitSyncChange.DeletedInFulow),
    };

    /// <summary>
    /// The items to apply: the selected ones, or exactly <paramref name="keys"/> when given (conflicts and blocked items
    /// included, so Manual conflicts can be chosen). In dependency order: calendars, jobs and workflows are created and
    /// updated first, then deletes run workflows first.
    /// </summary>
    public static List<GitSyncPlanItem> ItemsToApply(GitSyncPlan plan, IReadOnlyCollection<string> keys)
    {
        var chosen = keys is { Count: > 0 }
            ? plan.Items.Where(i => keys.Contains(i.Key) && i.Action != GitSyncAction.None).ToList()
            : plan.Items.Where(i => i.Selected && i.Action != GitSyncAction.None).ToList();

        return
        [
            .. chosen.Where(i => i.Action != GitSyncAction.Delete).OrderBy(i => Rank(i.Kind)),
            .. chosen.Where(i => i.Action == GitSyncAction.Delete).OrderByDescending(i => Rank(i.Kind)),
        ];
    }

    /// <summary>
    /// The state after a pull applied <paramref name="applied"/>: those items take the hash of their file (or leave the
    /// state when deleted); items unchanged on both sides take their common hash; the rest keep what they had.
    /// </summary>
    public static Dictionary<string, string> StateAfterPull(GitSyncPlan plan, IReadOnlyDictionary<string, string> baseState, IEnumerable<GitSyncPlanItem> applied)
    {
        var state = new Dictionary<string, string>(baseState ?? new Dictionary<string, string>(), StringComparer.Ordinal);

        foreach (var item in plan.Items.Where(i => i.Change == GitSyncChange.Unchanged))
            state[item.Key] = item.RepositoryHash;

        foreach (var item in applied)
        {
            if (item.Action == GitSyncAction.Delete)
                state.Remove(item.Key);
            else
                state[item.Key] = item.RepositoryHash;
        }

        return state;
    }

    /// <summary>
    /// The state after a push: the project as it was pushed.
    /// </summary>
    public static Dictionary<string, string> StateAfterPush(GitOpsSnapshot project) => project.Items.ToDictionary(i => i.Key, i => i.Value.Hash, StringComparer.Ordinal);

    /// <summary>
    /// Items a push would overwrite: changed in the repository since the last sync and not the same in Fulow.
    /// </summary>
    public static List<GitSyncPlanItem> UnpulledChanges(GitSyncPlan plan) => [.. plan.Items.Where(i => i.Change is GitSyncChange.ChangedInRepository or GitSyncChange.AddedInRepository or GitSyncChange.DeletedInRepository
                                                                                                    || i.Conflict)];

    private static int Rank(GitItemKind kind) => kind switch
    {
        // Limits and calendars first: jobs and workflows name them.
        GitItemKind.Calendar or GitItemKind.RateLimit or GitItemKind.ConcurrencyLimit => 0,
        GitItemKind.Job => 1,
        GitItemKind.Workflow => 2,
        _ => 3,
    };

    private static GitSyncPlanItem PlanItem(string key, GitOpsItem file, GitOpsItem current, string known, GitConflictPolicy policy, bool allowDeletes)
    {
        var any = file ?? current;
        var fields = file != null && current != null ? ChangedFields(file.Spec, current.Spec) : [];

        GitSyncPlanItem Item(GitSyncChange change, GitSyncAction action, bool conflict = false, string note = null) => new()
        {
            Key = key,
            Kind = any.Kind,
            Id = any.Id,
            Name = file?.Name ?? current.Name,
            Path = file?.Path,
            Change = change,
            Action = action,
            Conflict = conflict,
            Selected = action != GitSyncAction.None && (!conflict || policy == GitConflictPolicy.RepositoryWins),
            ChangedFields = fields,
            Note = note,
            RepositoryHash = file?.Hash,
            Spec = file?.Spec,
        };

        GitSyncPlanItem Conflicting(GitSyncChange change, GitSyncAction repositoryAction)
        {
            if (repositoryAction == GitSyncAction.Delete && !allowDeletes)
                return Item(change, GitSyncAction.None, true, "Its file was removed from the repository, but pulls do not delete. Turn on deletes to remove it.");

            return policy switch
            {
                GitConflictPolicy.RepositoryWins => Item(change, repositoryAction, true, "Changed on both sides: the repository wins."),
                GitConflictPolicy.FulowWins => Item(change, GitSyncAction.None, true, "Changed on both sides: Fulow wins, the next push writes it to the repository."),
                _ => Item(change, repositoryAction, true, "Changed on both sides: choose it to take the repository's version."),
            };
        }

        if (file != null && current != null)
        {
            if (file.Hash == current.Hash)
                return Item(GitSyncChange.Unchanged, GitSyncAction.None);

            if (known == null)
                return Conflicting(GitSyncChange.ChangedInBoth, GitSyncAction.Update);

            if (file.Hash == known)
                return Item(GitSyncChange.ChangedInFulow, GitSyncAction.None, note: "Changed in Fulow: the next push writes it to the repository.");

            if (current.Hash == known)
                return Item(GitSyncChange.ChangedInRepository, GitSyncAction.Update);

            return Conflicting(GitSyncChange.ChangedInBoth, GitSyncAction.Update);
        }

        if (file != null)
        {
            if (known == null)
                return Item(GitSyncChange.AddedInRepository, GitSyncAction.Create);

            if (file.Hash == known)
                return Item(GitSyncChange.DeletedInFulow, GitSyncAction.None, note: "Deleted in Fulow: the next push removes its file.");

            return Conflicting(GitSyncChange.DeletedAndChanged, GitSyncAction.Create);
        }

        if (known == null)
            return Item(GitSyncChange.AddedInFulow, GitSyncAction.None, note: "New in Fulow: the next push adds its file.");

        if (current.Hash == known)
        {
            return allowDeletes
                ? Item(GitSyncChange.DeletedInRepository, GitSyncAction.Delete)
                : Item(GitSyncChange.DeletedInRepository, GitSyncAction.None, note: "Its file was removed from the repository, but pulls do not delete. Turn on deletes to remove it.");
        }

        return Conflicting(GitSyncChange.DeletedAndChanged, GitSyncAction.Delete);
    }

    /// <summary>
    /// Workflows whose steps run jobs that will not exist, and jobs whose calendars will not, cannot be applied alone.
    /// </summary>
    private static void CheckReferences(GitSyncPlan plan, GitOpsSnapshot repository, GitOpsSnapshot project)
    {
        bool Exists(GitItemKind kind, Guid id)
        {
            var key = $"{GitOpsFormat.KindName(kind)}:{id}";

            // After the pull: there when the project has it and the pull does not delete it, or the pull creates it.
            var item = plan.Items.Find(i => i.Key == key);

            return item == null
                ? project.Items.ContainsKey(key)
                : item.Action == GitSyncAction.Create || project.Items.ContainsKey(key) && item.Action != GitSyncAction.Delete;
        }

        foreach (var item in plan.Items.Where(i => i.Action is GitSyncAction.Create or GitSyncAction.Update))
        {
            var missing = item.Spec switch
            {
                GitWorkflowSpec workflow => (workflow.Definition?.Steps ?? []).Where(s => s.JobId is Guid jobId && !Exists(GitItemKind.Job, jobId)).Select(s => $"job {s.JobId} of step '{s.StepName ?? s.Key}'").ToList(),
                GitJobSpec job => (job.CalendarIds ?? []).Where(id => !Exists(GitItemKind.Calendar, id)).Select(id => $"calendar {id}").ToList(),
                GitTriggerSpec trigger => Exists(GitItemKind.Workflow, trigger.WorkflowId) ? [] : [$"workflow {trigger.WorkflowId}"],
                GitAppSpec app => (app.Definition?.WorkflowIds() ?? []).Where(id => !Exists(GitItemKind.Workflow, id)).Select(id => $"workflow {id}")
                                     .Concat((app.Definition?.JobIds() ?? []).Where(id => !Exists(GitItemKind.Job, id)).Select(id => $"job {id}")).ToList(),
                _ => [],
            };

            if (missing.Count > 0)
            {
                item.Selected = false;
                item.Note = $"It refers to {string.Join(", ", missing.Take(3))}{(missing.Count > 3 ? ", …" : string.Empty)}, which is neither in the project nor in the repository.";
            }
        }

        // A job that a workflow staying in the project still runs is not deleted.
        foreach (var item in plan.Items.Where(i => i.Action == GitSyncAction.Delete && i.Kind == GitItemKind.Job))
        {
            var users = project.Items.Values.Where(w => w.Spec is GitWorkflowSpec spec && spec.Definition?.Steps?.Any(s => s.JobId == item.Id) == true && Exists(GitItemKind.Workflow, w.Id)).Select(w => w.Name).ToList();

            if (users.Count > 0)
            {
                item.Selected = false;
                item.Note = $"Workflows that stay still run it: {string.Join(", ", users.Take(3))}.";
            }
        }
    }

    private static List<string> ChangedFields(object left, object right)
    {
        var a = JsonSerializer.SerializeToNode(left, left.GetType(), GitOpsFormat.Json) as JsonObject ?? [];
        var b = JsonSerializer.SerializeToNode(right, right.GetType(), GitOpsFormat.Json) as JsonObject ?? [];

        return [.. a.Select(p => p.Key).Union(b.Select(p => p.Key)).Where(k => !JsonNode.DeepEquals(a[k], b[k])).Order(StringComparer.Ordinal)];
    }
}
