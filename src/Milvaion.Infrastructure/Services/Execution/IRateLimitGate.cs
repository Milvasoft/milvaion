using Milvaion.Application.Execution;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Spends the rate limits of a job. All of them or none: a run that finds one limit full gives back what it took from the others.
/// </summary>
public interface IRateLimitGate
{
    /// <summary>
    /// Spends the units of every rate limit the job uses.
    /// </summary>
    Task<RateLimitDecision> TryConsumeAsync(ScheduledJob job, CancellationToken cancellationToken);
}
