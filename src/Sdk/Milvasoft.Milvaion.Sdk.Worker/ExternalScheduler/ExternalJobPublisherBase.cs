using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;

/// <summary>
/// Shared implementation of the Quartz.NET and Hangfire external job publishers.
/// Publishing only serializes the message and puts it into <see cref="BufferedExternalEventPublisher"/>: the returned task is
/// already completed, so a job never waits for RabbitMQ or the API. A background loop sends the events in order.
/// </summary>
public abstract class ExternalJobPublisherBase : IAsyncDisposable
{
    private readonly BufferedExternalEventPublisher _buffer;

    /// <summary>
    /// Creates the publisher from the worker options.
    /// </summary>
    protected ExternalJobPublisherBase(IOptions<WorkerOptions> workerOptions, ILoggerFactory loggerFactory)
        : this(new BufferedExternalEventPublisher(workerOptions?.Value ?? new WorkerOptions(), loggerFactory?.CreateMilvaLogger<BufferedExternalEventPublisher>()))
    {
    }

    /// <summary>
    /// Creates the publisher on top of an existing buffer (for tests or custom transports).
    /// </summary>
    protected ExternalJobPublisherBase(BufferedExternalEventPublisher buffer) => _buffer = buffer;

    /// <summary>
    /// The buffer behind this publisher: counts of waiting and dropped events.
    /// </summary>
    public BufferedExternalEventPublisher Buffer => _buffer;

    /// <summary>
    /// Queues a job registration message.
    /// </summary>
    public Task PublishJobRegistrationAsync(ExternalJobRegistrationMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        _buffer.Enqueue(WorkerConstant.Queues.ExternalJobRegistration, JsonSerializer.SerializeToUtf8Bytes(message));

        return Task.CompletedTask;
    }

    /// <summary>
    /// Queues a job occurrence lifecycle event.
    /// </summary>
    public Task PublishOccurrenceEventAsync(ExternalJobOccurrenceMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        _buffer.Enqueue(WorkerConstant.Queues.ExternalJobOccurrence, JsonSerializer.SerializeToUtf8Bytes(message));

        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits until everything queued so far was sent, or until the timeout passes.
    /// </summary>
    public Task<bool> FlushAsync(TimeSpan timeout) => _buffer.FlushAsync(timeout);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _buffer.DisposeAsync();

        GC.SuppressFinalize(this);
    }
}
