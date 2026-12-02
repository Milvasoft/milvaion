using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Job cancellation signals over <see cref="ISignalBus"/>.
/// </summary>
/// <remarks>
/// NOTIFY does not report how many sessions received a signal, so publishing returns 1 for "sent".
/// </remarks>
public class PostgresCancellationBus(ISignalBus signals, PostgresOutageGuard outage, ILoggerFactory loggerFactory) : ICancellationBus
{
    internal const string ChannelName = "milvaion_job_cancelled";

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresCancellationBus>();
    private readonly Lock _lock = new();
    private readonly List<IAsyncDisposable> _subscriptions = [];

    /// <inheritdoc/>
    public Task<long> PublishCancellationAsync(Guid jobId, CancellationToken cancellationToken = default) => outage.RunAsync<long>(async () =>
    {
        await signals.PublishAsync(ChannelName, jobId.ToString(), cancellationToken);

        return 1;
    });

    /// <inheritdoc/>
    public async Task SubscribeToCancellationsAsync(Action<Guid> onCancellation, CancellationToken cancellationToken = default)
    {
        var subscription = await signals.SubscribeAsync(ChannelName, payload =>
        {
            if (Guid.TryParse(payload, out var jobId))
                onCancellation(jobId);
            else if (payload != null)
                _logger.Warning("Received invalid cancellation message: {Message}", payload);
        }, cancellationToken);

        lock (_lock)
            _subscriptions.Add(subscription);
    }

    /// <inheritdoc/>
    public async Task UnsubscribeFromCancellationsAsync()
    {
        List<IAsyncDisposable> subscriptions;

        lock (_lock)
        {
            subscriptions = [.. _subscriptions];
            _subscriptions.Clear();
        }

        foreach (var subscription in subscriptions)
            await subscription.DisposeAsync();
    }
}

/// <summary>
/// Publishes occurrence cancellations for the worker gateway to pass on. Message body as on Redis.
/// </summary>
public class PostgresJobCancellationService(ISignalBus signals, PostgresOutageGuard outage) : IJobCancellationService
{
    /// <summary>
    /// Channel the occurrence cancellations are published on.
    /// </summary>
    public const string ChannelName = "milvaion_occurrence_cancelled";

    // NOTIFY payloads are limited to 8000 bytes.
    private const int _maxReasonLength = 1000;

    /// <inheritdoc/>
    public Task<long> PublishCancellationAsync(Guid correlationId, Guid jobId, Guid occurrenceId, string reason, CancellationToken cancellationToken = default) => outage.RunAsync<long>(async () =>
    {
        var message = new
        {
            CorrelationId = correlationId.ToString(),
            JobId = jobId.ToString(),
            OccurrenceId = occurrenceId.ToString(),
            Reason = reason?.Length > _maxReasonLength ? reason[.._maxReasonLength] : reason
        };

        await signals.PublishAsync(ChannelName, JsonSerializer.Serialize(message), cancellationToken);

        return 1;
    });
}
