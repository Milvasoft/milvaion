using Milvaion.Application.Dtos.IssueTrackerDtos;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Opens Jira issues for failed executions, comments on them and closes them when the failures are resolved; resolves
/// failures whose issue is closed in Jira.
/// </summary>
public interface IIssueTracker
{
    /// <summary>The setting of the current project.</summary>
    Task<IssueTrackerSettingDto> GetSettingAsync(CancellationToken cancellationToken);

    /// <summary>Saves the setting of the current project.</summary>
    /// <exception cref="IssueTrackerException">A value cannot be used.</exception>
    Task<IssueTrackerSettingDto> SaveSettingAsync(IssueTrackerSettingDto setting, CancellationToken cancellationToken);

    /// <summary>
    /// Asks Jira for the transitions of one issue of the project, so the closing one can be picked.
    /// </summary>
    Task<List<IssueTransitionDto>> ListTransitionsAsync(string issueKey, CancellationToken cancellationToken);

    /// <summary>The issues of these failures of the current project.</summary>
    Task<List<FailureIssueDto>> GetIssuesAsync(IReadOnlyCollection<Guid> failedOccurrenceIds, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the issue of a failure of the current project now, or comments on the open issue of its job. Waits for Jira.
    /// </summary>
    /// <exception cref="IssueTrackerException">Tracking is off, or Jira refused.</exception>
    Task<FailureIssueDto> OpenAsync(Guid failedOccurrenceId, CancellationToken cancellationToken);

    /// <summary>
    /// Failures were resolved in Milvaion: in the background, comments on their issues and closes those with no
    /// unresolved failure left.
    /// </summary>
    void FailuresResolved(IReadOnlyCollection<Guid> failedOccurrenceIds);

    /// <summary>
    /// A webhook delivery of Jira for a project: when an issue reaches a done status, its failures are resolved.
    /// </summary>
    /// <returns>How many failures were resolved; null when the delivery was refused (unknown project, bad signature).</returns>
    Task<int?> HandleWebhookAsync(string projectSlug, string signature, byte[] body, CancellationToken cancellationToken);
}

/// <summary>
/// Something the issue tracking cannot do, in words a user can act on.
/// </summary>
public sealed class IssueTrackerException(string message, Exception inner = null) : Exception(message, inner);
