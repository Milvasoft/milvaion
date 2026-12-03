namespace Milvaion.Application.Interfaces.Workflows;

/// <summary>
/// Tells the workflow engine that something happened to runs: a step finished, an event came, an approval was answered.
/// Any engine instance then takes the runs up.
/// </summary>
public interface IWorkflowEngineSignal
{
    /// <summary>
    /// Name of the signal bus channel the engine instances listen on.
    /// </summary>
    const string ChannelName = "milvaion:workflow_engine";

    /// <summary>
    /// Marks runs for the engine and wakes it. Runs that have finished are left alone.
    /// </summary>
    Task RunsChangedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Jobs that agents of these runs started have ended: their Agent nodes go on. Agents start their jobs with the id of
    /// their run as the correlation id of the occurrence.
    /// </summary>
    Task AgentWorkEndedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Marks a run for the engine and wakes it.
    /// </summary>
    Task RunChangedAsync(Guid runId, CancellationToken cancellationToken = default) => RunsChangedAsync([runId], cancellationToken);

    /// <summary>
    /// Wakes the engine instances without marking anything, for example after new runs were created.
    /// </summary>
    Task WakeAsync(CancellationToken cancellationToken = default);
}
