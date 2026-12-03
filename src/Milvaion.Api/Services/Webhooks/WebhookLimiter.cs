using Microsoft.Extensions.Options;
using System.Threading.RateLimiting;

namespace Milvaion.Api.Services.Webhooks;

/// <summary>
/// Limits of this API instance: requests per trigger and minute, and requests that wait for their run.
/// </summary>
public sealed class WebhookLimiter(IOptions<WebhookOptions> options) : IDisposable
{
    private readonly PartitionedRateLimiter<WorkflowTrigger> _perTrigger = PartitionedRateLimiter.Create<WorkflowTrigger, (Guid, int)>(trigger =>
        RateLimitPartition.GetFixedWindowLimiter((trigger.Id, trigger.RateLimitPerMinute), key => new FixedWindowRateLimiterOptions
        {
            PermitLimit = key.Item2,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));

    /// <summary>
    /// Slots of requests that wait for their run.
    /// </summary>
    public SemaphoreSlim Waiting { get; } = new(Math.Max(0, options.Value.MaxWaitingRequests));

    /// <summary>
    /// Whether the trigger takes another request in this minute.
    /// </summary>
    public bool TryAcquire(WorkflowTrigger trigger)
    {
        using var lease = _perTrigger.AttemptAcquire(trigger);

        return lease.IsAcquired;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _perTrigger.Dispose();
        Waiting.Dispose();
    }
}
