using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Publishes real-time events for job occurrence updates via SignalR.
/// </summary>
public interface IJobOccurrenceEventPublisher
{
    /// <summary>
    /// Publishes a log added event for a specific occurrence.
    /// </summary>
    Task PublishLogAddedAsync(Guid occurrenceId, object log, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes an occurrence created event to all clients.
    /// </summary>
    Task PublishOccurrenceCreatedAsync(List<JobOccurrence> occurrences, IMilvaLogger logger, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes an occurrence updated event to specific occurrence subscribers and all clients.
    /// Also handles group cleanup when occurrence reaches final state.
    /// </summary>
    Task PublishOccurrenceUpdatedAsync(List<JobOccurrence> occurrences, IMilvaLogger logger, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes changes of workflow runs and their steps (<c>WorkflowRunUpdated</c>).
    /// </summary>
    Task PublishWorkflowRunUpdatedAsync(List<WorkflowRunUpdate> updates, IMilvaLogger logger, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// A change of a workflow run, or of one of its steps when <paramref name="StepKey"/> is set.
/// </summary>
/// <param name="RunId">Run id.</param>
/// <param name="WorkflowId">Workflow id.</param>
/// <param name="ProjectId">Project of the run.</param>
/// <param name="Status">Status of the run.</param>
/// <param name="StepKey">Key of the step that changed.</param>
/// <param name="StepStatus">Status of the step.</param>
public sealed record WorkflowRunUpdate(Guid RunId, Guid WorkflowId, int ProjectId, WorkflowStatus Status, string StepKey, WorkflowStepStatus? StepStatus);
