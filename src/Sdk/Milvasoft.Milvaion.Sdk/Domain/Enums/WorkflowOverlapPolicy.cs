namespace Milvasoft.Milvaion.Sdk.Domain.Enums;

/// <summary>
/// What happens to a workflow run that is due while as many runs of the workflow as allowed are active.
/// </summary>
public enum WorkflowOverlapPolicy
{
    /// <summary>
    /// Runs overlap freely.
    /// </summary>
    Allow,

    /// <summary>
    /// The run does not start.
    /// </summary>
    Skip,

    /// <summary>
    /// The run waits until another one has finished.
    /// </summary>
    Queue,
}
