using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// The Git repository a project keeps its jobs, workflows and calendars in (GitOps). One per project.
/// </summary>
/// <remarks>
/// <para>Push writes the project's definitions as files under <see cref="Path"/> on <see cref="Branch"/> and commits
/// them; pull reads the files, plans what would be created, updated and deleted, and applies the plan once approved.</para>
/// <para><see cref="SyncState"/> holds the hash of every item as it was at the last push or pull. With it a later pull
/// tells a change made in the repository from one made in Milvaion, and a change made on both sides is a conflict that
/// <see cref="ConflictPolicy"/> settles.</para>
/// </remarks>
[Table(TableNames.GitSyncConnections)]
[Index(nameof(ProjectId), IsUnique = true)]
public class GitSyncConnection : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Clone address: <c>https://…</c>, <c>ssh://…</c> or <c>git@host:owner/repo.git</c>.
    /// </summary>
    [Required]
    [MaxLength(500)]
    public string RepositoryUrl { get; set; }

    /// <summary>
    /// Branch to read and write.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string Branch { get; set; }

    /// <summary>
    /// Folder of the repository the files are in; empty for the root.
    /// </summary>
    [MaxLength(300)]
    public string Path { get; set; }

    /// <summary>
    /// How Milvaion signs in to the repository.
    /// </summary>
    public GitAuthKind AuthKind { get; set; }

    /// <summary>
    /// Name of the project secret that holds the access token or the private SSH key.
    /// </summary>
    [MaxLength(100)]
    public string SecretName { get; set; }

    /// <summary>
    /// User name sent with an access token over HTTPS; <c>x-access-token</c> when empty (GitHub, Gitea). Azure DevOps and
    /// Bitbucket accept any non-empty name, GitLab wants <c>oauth2</c>.
    /// </summary>
    [MaxLength(100)]
    public string TokenUserName { get; set; }

    /// <summary>
    /// What a pull does with an item changed both in the repository and in Milvaion since the last sync.
    /// </summary>
    public GitConflictPolicy ConflictPolicy { get; set; }

    /// <summary>
    /// Whether a pull may delete jobs, workflows and calendars whose files were removed from the repository.
    /// </summary>
    public bool AllowDeletes { get; set; }

    /// <summary>
    /// Whether the repository is pulled on a schedule.
    /// </summary>
    public bool ScheduledSyncEnabled { get; set; }

    /// <summary>
    /// Minutes between scheduled pulls (at least 5).
    /// </summary>
    public int ScheduledSyncIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Whether a scheduled pull only plans and records what it would do, changing nothing.
    /// </summary>
    public bool ScheduledSyncDryRun { get; set; } = true;

    /// <summary>
    /// When the next scheduled pull is due.
    /// </summary>
    public DateTime? NextScheduledSyncAt { get; set; }

    /// <summary>
    /// When the repository was last pushed to or pulled from (a plan alone does not count).
    /// </summary>
    public DateTime? LastSyncAt { get; set; }

    /// <summary>
    /// Push, Pull, ScheduledPull, ScheduledPlan or Plan.
    /// </summary>
    [MaxLength(32)]
    public string LastOperation { get; set; }

    /// <summary>
    /// Succeeded, Failed or Conflicts.
    /// </summary>
    [MaxLength(32)]
    public string LastStatus { get; set; }

    /// <summary>
    /// What the last operation did or why it failed.
    /// </summary>
    [MaxLength(2000)]
    public string LastMessage { get; set; }

    /// <summary>
    /// When the last operation ran.
    /// </summary>
    public DateTime? LastOperationAt { get; set; }

    /// <summary>
    /// Commit the last push made or the last pull read.
    /// </summary>
    [MaxLength(64)]
    public string LastCommit { get; set; }

    /// <summary>
    /// Hash of every item (<c>job:&lt;id&gt;</c>, <c>workflow:&lt;id&gt;</c>, <c>calendar:&lt;id&gt;</c>) as it was at the last push or pull.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public Dictionary<string, string> SyncState { get; set; } = [];
}
