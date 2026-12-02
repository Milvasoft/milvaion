namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// PostgreSQL transport settings (<c>MilvaionConfig:PostgresTransport</c>). Used when <see cref="TransportOptions.Type"/> is Postgres.
/// </summary>
public class PostgresTransportOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:PostgresTransport";

    /// <summary>
    /// How long a message stays with a consumer that stops renewing it (default: 60). A crashed consumer's messages are
    /// delivered again after this time.
    /// </summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>
    /// How often a consumer looks for messages when no notification arrives (default: 1000).
    /// </summary>
    public int PollIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Deliveries without an answer after which a message is dead-lettered (default: 10). A requeued message does not count.
    /// </summary>
    public int MaxDeliveries { get; set; } = 10;

    /// <summary>
    /// Days a message is kept in a <c>.dead</c> queue (default: 14).
    /// </summary>
    public int DeadLetterRetentionDays { get; set; } = 14;

    /// <summary>
    /// Waiting messages at which a queue is reported with a warning (default: 5000).
    /// </summary>
    public long QueueDepthWarningThreshold { get; set; } = 5000;

    /// <summary>
    /// Waiting messages at which a queue is reported as critical (default: 10000).
    /// </summary>
    public long QueueDepthCriticalThreshold { get; set; } = 10000;
}
