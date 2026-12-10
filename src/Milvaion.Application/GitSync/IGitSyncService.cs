using System.Text.Json.Serialization;

namespace Milvaion.Application.GitSync;

/// <summary>
/// The Git connection of a project as the panel shows it. The credential itself is never returned: only the name of the
/// project secret that holds it.
/// </summary>
public class GitSyncConnectionDto
{
    /// <summary>Repository URL: https://… or ssh (git@host:owner/repo.git, ssh://…).</summary>
    public string RepositoryUrl { get; set; }

    /// <summary>Branch.</summary>
    public string Branch { get; set; }

    /// <summary>Folder in the repository; empty for the root.</summary>
    public string Path { get; set; }

    /// <summary>How to sign in.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public GitAuthKind AuthKind { get; set; }

    /// <summary>Name of the project secret with the access token or the private SSH key.</summary>
    public string SecretName { get; set; }

    /// <summary>User name sent with the token over https; <c>x-access-token</c> when empty (GitHub, GitLab, Gitea).</summary>
    public string TokenUserName { get; set; }

    /// <summary>Who wins when an item changed on both sides.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public GitConflictPolicy ConflictPolicy { get; set; }

    /// <summary>Whether a pull deletes items whose files were removed.</summary>
    public bool AllowDeletes { get; set; }

    /// <summary>Whether the repository is checked on a schedule.</summary>
    public bool ScheduledSyncEnabled { get; set; }

    /// <summary>Minutes between scheduled checks.</summary>
    public int ScheduledSyncIntervalMinutes { get; set; } = 60;

    /// <summary>Whether a scheduled check only plans (and reports) instead of applying.</summary>
    public bool ScheduledSyncDryRun { get; set; } = true;

    /// <summary>When the next scheduled check runs.</summary>
    public DateTime? NextScheduledSyncAt { get; set; }

    /// <summary>When a pull or push last changed something.</summary>
    public DateTime? LastSyncAt { get; set; }

    /// <summary>Last operation: Plan, Pull, Push or ScheduledSync.</summary>
    public string LastOperation { get; set; }

    /// <summary>Succeeded, Failed or NothingToDo.</summary>
    public string LastStatus { get; set; }

    /// <summary>What the last operation reported.</summary>
    public string LastMessage { get; set; }

    /// <summary>When the last operation ran.</summary>
    public DateTime? LastOperationAt { get; set; }

    /// <summary>The commit of the last pull or push.</summary>
    public string LastCommit { get; set; }

    /// <summary>Items known from the last sync.</summary>
    public int TrackedItems { get; set; }

    /// <summary>The connection as a DTO.</summary>
    public static GitSyncConnectionDto From(GitSyncConnection connection) => connection == null ? null : new()
    {
        RepositoryUrl = connection.RepositoryUrl,
        Branch = connection.Branch,
        Path = connection.Path,
        AuthKind = connection.AuthKind,
        SecretName = connection.SecretName,
        TokenUserName = connection.TokenUserName,
        ConflictPolicy = connection.ConflictPolicy,
        AllowDeletes = connection.AllowDeletes,
        ScheduledSyncEnabled = connection.ScheduledSyncEnabled,
        ScheduledSyncIntervalMinutes = connection.ScheduledSyncIntervalMinutes,
        ScheduledSyncDryRun = connection.ScheduledSyncDryRun,
        NextScheduledSyncAt = connection.NextScheduledSyncAt,
        LastSyncAt = connection.LastSyncAt,
        LastOperation = connection.LastOperation,
        LastStatus = connection.LastStatus,
        LastMessage = connection.LastMessage,
        LastOperationAt = connection.LastOperationAt,
        LastCommit = connection.LastCommit,
        TrackedItems = connection.SyncState?.Count ?? 0,
    };
}

/// <summary>
/// What a push did.
/// </summary>
public sealed class GitPushResult
{
    /// <summary>The new commit; null when nothing changed.</summary>
    public string Commit { get; init; }

    /// <summary>Files written.</summary>
    public int Files { get; init; }

    /// <summary>Whether there was nothing to commit.</summary>
    public bool NothingToCommit { get; init; }

    /// <summary>Items changed in the repository since the last sync that the push refused to overwrite. Pull them, or push with force.</summary>
    public List<GitSyncPlanItem> Blocked { get; init; } = [];
}

/// <summary>
/// What a pull applied.
/// </summary>
public sealed class GitPullResult
{
    /// <summary>The commit applied.</summary>
    public string Commit { get; init; }

    /// <summary>Items created.</summary>
    public int Created { get; set; }

    /// <summary>Items updated.</summary>
    public int Updated { get; set; }

    /// <summary>Items deleted.</summary>
    public int Deleted { get; set; }

    /// <summary>Items that could not be applied, with the reason.</summary>
    public List<string> Failed { get; init; } = [];
}

/// <summary>
/// Git sync of a project: exports jobs, workflows and calendars as files, pushes them, and plans and applies pulls.
/// Every method works on the given project, whatever the scope of the caller.
/// </summary>
public interface IGitSyncService
{
    /// <summary>The connection; null when the project has none.</summary>
    Task<GitSyncConnection> GetConnectionAsync(int projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates or updates the connection. Changing the repository, branch or folder forgets the state of the last sync.
    /// </summary>
    /// <exception cref="ArgumentException">A value is not valid; the message says which.</exception>
    Task<GitSyncConnection> SaveConnectionAsync(int projectId, GitSyncConnectionDto settings, CancellationToken cancellationToken = default);

    /// <summary>Removes the connection. The repository stays as it is.</summary>
    Task<bool> DeleteConnectionAsync(int projectId, CancellationToken cancellationToken = default);

    /// <summary>Reads the branch and plans what a pull would do.</summary>
    Task<GitSyncPlan> PlanPullAsync(int projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Pulls: plans again and applies the selected items, or exactly <paramref name="keys"/>. When
    /// <paramref name="expectedCommit"/> is given and the branch moved since, nothing is applied.
    /// </summary>
    Task<GitPullResult> PullAsync(int projectId, string expectedCommit, IReadOnlyCollection<string> keys, string userName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the project's items to the branch and pushes. Refuses when the repository has changes since the last sync
    /// that the push would overwrite, unless <paramref name="force"/>.
    /// </summary>
    Task<GitPushResult> PushAsync(int projectId, string message, bool force, string authorName, string authorEmail, CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs the scheduled checks that are due: a plan (dry run) or a pull of the selected items.
    /// </summary>
    /// <returns>How many connections were checked.</returns>
    Task<int> RunScheduledAsync(CancellationToken cancellationToken = default);
}
