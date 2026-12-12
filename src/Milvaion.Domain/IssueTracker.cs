using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// How the failed executions of a project are tracked in Jira: which connection opens the issues, in which Jira project,
/// whether a failure opens one by itself, and how an issue is closed. One per project.
/// </summary>
/// <remarks>
/// Jira is called through a Jira connector connection of the project, from the API, the way connector polling triggers
/// call a service: the connection's secrets are put into the request there and kept nowhere else.
/// </remarks>
[Table(TableNames.IssueTrackerSettings)]
[Index(nameof(ProjectId), IsUnique = true)]
public class IssueTrackerSetting : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>Whether issues are opened and closed at all.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>The Jira connection (connector key <c>jira</c>) of the project that is used.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Key of the Jira project the issues go to, for example OPS.</summary>
    [Required]
    [MaxLength(50)]
    public string JiraProject { get; set; }

    /// <summary>Name of the issue type, for example Bug.</summary>
    [Required]
    [MaxLength(100)]
    public string IssueType { get; set; }

    /// <summary>Labels put on every issue, separated by commas.</summary>
    [MaxLength(500)]
    public string Labels { get; set; }

    /// <summary>
    /// Whether a failure opens an issue by itself. A job that already has an open issue gets a comment on it instead of a
    /// second issue.
    /// </summary>
    public bool AutoOpen { get; set; }

    /// <summary>
    /// Id of the Jira transition that closes an issue (for example the one to Done). Empty: resolving a failure only
    /// comments on its issue.
    /// </summary>
    [MaxLength(50)]
    public string CloseTransition { get; set; }

    /// <summary>
    /// Name of the project secret that signs Jira's webhook. Empty: issues closed in Jira do not resolve failures.
    /// </summary>
    [MaxLength(100)]
    public string WebhookSecretName { get; set; }
}

/// <summary>
/// The Jira issue of a failed execution. Several failures of the same job can share one issue.
/// </summary>
[Table(TableNames.FailureIssues)]
[Index(nameof(FailedOccurrenceId), IsUnique = true)]
[Index(nameof(ProjectId), nameof(JobId), nameof(State))]
[Index(nameof(ProjectId), nameof(IssueKey))]
public class FailureIssue : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The failed execution.</summary>
    public Guid FailedOccurrenceId { get; set; }

    /// <summary>Job of the failed execution.</summary>
    public Guid JobId { get; set; }

    /// <summary>Key of the issue, for example OPS-12. Empty until Jira answers.</summary>
    [MaxLength(50)]
    public string IssueKey { get; set; }

    /// <summary>Address of the issue in Jira.</summary>
    [MaxLength(500)]
    public string IssueUrl { get; set; }

    /// <summary>Where the issue stands.</summary>
    public FailureIssueState State { get; set; }

    /// <summary>What the last call to Jira that did not work said.</summary>
    [MaxLength(1000)]
    public string LastError { get; set; }
}

/// <summary>Where the issue of a failure stands.</summary>
public enum FailureIssueState : byte
{
    /// <summary>Jira is being asked to create it.</summary>
    Opening = 0,

    /// <summary>It is open in Jira.</summary>
    Open = 1,

    /// <summary>Jira is being asked to close it.</summary>
    Closing = 2,

    /// <summary>It is closed.</summary>
    Closed = 3,

    /// <summary>Jira could not create it; <see cref="FailureIssue.LastError"/> says why. It can be tried again.</summary>
    Failed = 4,
}
