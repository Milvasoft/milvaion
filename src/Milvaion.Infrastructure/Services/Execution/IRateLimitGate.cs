namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Whether a run may spend its rate limit units now.
/// </summary>
/// <param name="Allowed">Whether the units were spent.</param>
/// <param name="Reason">Why not; null when allowed.</param>
/// <param name="RetryAt">When the window that is full frees; null when allowed.</param>
public sealed record RateLimitDecision(bool Allowed, string Reason = null, DateTime? RetryAt = null);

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
