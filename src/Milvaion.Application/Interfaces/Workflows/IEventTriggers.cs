using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;

namespace Milvaion.Application.Interfaces.Workflows;

/// <summary>
/// Tries the settings of an event trigger without starting anything.
/// </summary>
public interface IEventTriggerTester
{
    /// <summary>
    /// Reaches the source of the trigger, reads a few events and evaluates the condition and the input template on them.
    /// Nothing is acknowledged, marked, moved or deleted.
    /// </summary>
    /// <param name="trigger">The trigger, with its settings applied. It may not be saved.</param>
    /// <param name="config">Its settings, checked.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<WorkflowTriggerTestDto> TestAsync(WorkflowTrigger trigger, EventTriggerConfig config, CancellationToken cancellationToken);
}

/// <summary>
/// What event triggers keep besides the trigger row.
/// </summary>
public interface IEventTriggerStore
{
    /// <summary>
    /// Forgets the events a trigger handled, so the same files and values fire again.
    /// </summary>
    Task ForgetEventsAsync(Guid triggerId, CancellationToken cancellationToken);
}

/// <summary>
/// Gives back what a trigger holds outside Milvaion when it is deleted: the replication slot and publication a
/// database trigger made for itself.
/// </summary>
public interface IEventTriggerResources
{
    /// <summary>
    /// Drops what the trigger made for itself. Does not throw.
    /// </summary>
    /// <returns>What could not be dropped, in words a user can act on; null when there was nothing or all was dropped.</returns>
    Task<string> ReleaseAsync(WorkflowTrigger trigger, CancellationToken cancellationToken);
}

/// <summary>
/// Hears about the ends of job occurrences and workflow runs, and starts the runs of the flow triggers that wait for them.
/// </summary>
/// <remarks>
/// Called right after the end was written. It does not throw: what goes wrong is logged and kept as the trigger's last error.
/// </remarks>
public interface IFlowTriggerDispatcher
{
    /// <summary>
    /// Job occurrences that ended.
    /// </summary>
    /// <param name="occurrenceIds">Their ids. Ones that have not ended are skipped.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task OccurrencesEndedAsync(IReadOnlyCollection<Guid> occurrenceIds, CancellationToken cancellationToken);

    /// <summary>
    /// Workflow runs that ended.
    /// </summary>
    /// <param name="runIds">Their ids. Ones that have not ended are skipped.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RunsEndedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken);
}
