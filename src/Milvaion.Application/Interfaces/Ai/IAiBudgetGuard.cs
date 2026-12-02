using Milvaion.Application.Interfaces.Secrets;

namespace Milvaion.Application.Interfaces.Ai;

/// <summary>
/// Enforces AI budgets.
/// </summary>
/// <remarks>
/// The check happens before a call is dispatched, against what has been recorded so far. Calls that are already on their way
/// are not known yet, so spending can pass the limit by what they cost.
/// </remarks>
public interface IAiBudgetGuard
{
    /// <summary>
    /// Refuses a call when a stop budget of the project or the workflow is used up, or when such a budget exists and the cost
    /// of the call could not be known afterwards.
    /// </summary>
    /// <param name="projectId">Project of the call.</param>
    /// <param name="workflowId">Workflow of the call, if any.</param>
    /// <param name="hasPrices">Whether both prices of the connection are known.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="AiBudgetException">The call is refused.</exception>
    Task EnsureAllowedAsync(int projectId, Guid? workflowId, bool hasPrices, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends one alert per period for every budget of the project or the workflow that has been reached.
    /// </summary>
    Task AlertReachedAsync(int projectId, Guid? workflowId, CancellationToken cancellationToken = default);
}

/// <summary>
/// An AI call was refused by a budget. A job fails before it is sent, as for a missing secret.
/// </summary>
public class AiBudgetException(string message) : SecretResolutionException(message);
