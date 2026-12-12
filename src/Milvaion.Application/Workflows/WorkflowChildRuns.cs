namespace Milvaion.Application.Workflows;

/// <summary>
/// Runs that a SubWorkflow step, or an item of a ForEach step, started: what their end means for that step.
/// </summary>
public static class WorkflowChildRuns
{
    /// <summary>
    /// Longest error a step run keeps.
    /// </summary>
    public const int MaxErrorLength = 4000;

    /// <summary>
    /// The outcome the step that started a run takes when the run ends with <paramref name="status"/>: Completed on the
    /// <c>success</c> port when the run succeeded, otherwise Failed on the <c>error</c> port with the run's error.
    /// </summary>
    /// <param name="status">How the run ended.</param>
    /// <param name="runError">The error of the run, or the reason it was cancelled.</param>
    public static (WorkflowStepStatus Status, string Port, string Error) GetParentOutcome(WorkflowStatus status, string runError)
    {
        if (status is WorkflowStatus.Completed or WorkflowStatus.PartiallyCompleted)
            return (WorkflowStepStatus.Completed, WorkflowRunPlanner.SuccessPort, null);

        string error;

        if (status == WorkflowStatus.Cancelled)
            error = string.IsNullOrWhiteSpace(runError) ? "The run ended Cancelled." : $"The run ended Cancelled: {runError}";
        else
            error = runError ?? $"The run ended {status}.";

        return (WorkflowStepStatus.Failed, WorkflowRunPlanner.ErrorPort, error.Length > MaxErrorLength ? error[..MaxErrorLength] : error);
    }
}
