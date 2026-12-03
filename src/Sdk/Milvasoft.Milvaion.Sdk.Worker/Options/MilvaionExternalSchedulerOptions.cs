namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Configuration options for the Milvaion Quartz.NET and Hangfire integrations.
/// </summary>
public class MilvaionExternalSchedulerOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "Worker:ExternalScheduler";

    /// <summary>
    /// Source identifier for external jobs. (e.g., "Quartz")
    /// </summary>
    public string Source { get; set; }

    /// <summary>
    /// How many job events the in-memory buffer holds while they wait to be sent.
    /// A job never waits for the broker: its events go into this buffer and a background publisher sends them.
    /// When the buffer is full, the oldest events are dropped and counted in a warning.
    /// Default: 10000
    /// </summary>
    public int BufferCapacity { get; set; } = 10_000;

    /// <summary>
    /// How long the background publisher waits for RabbitMQ to accept a connection or a message before it treats the broker as unreachable.
    /// Default: 3 seconds
    /// </summary>
    public int ConnectTimeoutSeconds { get; set; } = 3;

    /// <summary>
    /// How long the background publisher waits before it tries an unreachable broker again.
    /// Default: 5 seconds
    /// </summary>
    public int RetryIntervalSeconds { get; set; } = 5;

    /// <summary>
    /// Keep events that could not be sent in a local SQLite file, so they survive a restart of the application while the broker is down.
    /// They are sent in order when the broker is back.
    /// Default: true
    /// </summary>
    public bool DurableOutbox { get; set; } = true;

    /// <summary>
    /// Folder of the durable outbox file. Defaults to <c>Worker:OfflineResilience:LocalStoragePath</c>.
    /// </summary>
    public string OutboxPath { get; set; }

    /// <summary>
    /// Maximum number of events kept in the durable outbox. Beyond it, the oldest events are dropped and counted in a warning.
    /// Default: 100000
    /// </summary>
    public int MaxOutboxSize { get; set; } = 100_000;
}
