using Milvaion.Domain;

namespace Milvaion.Application.Dtos.IssueTrackerDtos;

/// <summary>
/// How the failed executions of the current project are tracked in Jira.
/// </summary>
public sealed class IssueTrackerSettingDto
{
    /// <summary>Whether issues are opened and closed at all.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>The Jira connection of the project that opens the issues.</summary>
    public Guid? ConnectionId { get; set; }

    /// <summary>Key of the Jira project, for example OPS.</summary>
    public string JiraProject { get; set; }

    /// <summary>Issue type, for example Bug.</summary>
    public string IssueType { get; set; } = "Bug";

    /// <summary>Labels of every issue, separated by commas.</summary>
    public string Labels { get; set; }

    /// <summary>Whether a failure opens an issue by itself.</summary>
    public bool AutoOpen { get; set; }

    /// <summary>Id of the Jira transition that closes an issue. Empty: resolving only comments.</summary>
    public string CloseTransition { get; set; }

    /// <summary>Project secret that signs Jira's webhook. Empty: issues closed in Jira resolve nothing.</summary>
    public string WebhookSecretName { get; set; }

    /// <summary>Address to give Jira for its webhook. Read only.</summary>
    public string WebhookPath { get; set; }
}

/// <summary>
/// The Jira issue of a failed execution.
/// </summary>
public sealed class FailureIssueDto
{
    /// <summary>The failed execution.</summary>
    public Guid FailedOccurrenceId { get; set; }

    /// <summary>Key of the issue, for example OPS-12. Empty while it is being opened, or when that did not work.</summary>
    public string IssueKey { get; set; }

    /// <summary>Address of the issue in Jira.</summary>
    public string IssueUrl { get; set; }

    /// <summary>Where it stands.</summary>
    public FailureIssueState State { get; set; }

    /// <summary>Why the last call to Jira did not work.</summary>
    public string LastError { get; set; }

    /// <summary>Converts an entity.</summary>
    public static FailureIssueDto From(FailureIssue issue) => new()
    {
        FailedOccurrenceId = issue.FailedOccurrenceId,
        IssueKey = issue.IssueKey,
        IssueUrl = issue.IssueUrl,
        State = issue.State,
        LastError = issue.LastError,
    };
}

/// <summary>
/// The transitions of a Jira issue, to pick the closing one.
/// </summary>
/// <param name="Id">Id of the transition.</param>
/// <param name="Name">Its name, for example Done.</param>
public sealed record IssueTransitionDto(string Id, string Name);
