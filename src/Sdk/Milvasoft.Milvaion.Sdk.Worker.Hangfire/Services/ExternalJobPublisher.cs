using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;
using Milvasoft.Milvaion.Sdk.Worker.Options;

namespace Milvasoft.Milvaion.Sdk.Worker.Hangfire.Services;

/// <summary>
/// Interface for publishing external job messages to Milvaion.
/// </summary>
public interface IExternalJobPublisher : IAsyncDisposable
{
    /// <summary>
    /// Publishes a job registration message for upsert in Milvaion.
    /// </summary>
    Task PublishJobRegistrationAsync(ExternalJobRegistrationMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Publishes a job occurrence lifecycle event.
    /// </summary>
    Task PublishOccurrenceEventAsync(ExternalJobOccurrenceMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Publishes external job messages to Milvaion, over RabbitMQ or the worker gateway, without blocking the caller.
/// Messages go into a bounded in-memory buffer and a local durable outbox; a background publisher sends them in order
/// and catches up when the broker comes back. See <see cref="BufferedExternalEventPublisher"/>.
/// </summary>
public class ExternalJobPublisher : ExternalJobPublisherBase, IExternalJobPublisher
{
    /// <summary>
    /// Creates the publisher from the worker options.
    /// </summary>
    public ExternalJobPublisher(IOptions<WorkerOptions> workerOptions, ILoggerFactory loggerFactory) : base(workerOptions, loggerFactory)
    {
    }

    /// <summary>
    /// Creates the publisher on top of an existing buffer.
    /// </summary>
    public ExternalJobPublisher(BufferedExternalEventPublisher buffer) : base(buffer)
    {
    }
}
