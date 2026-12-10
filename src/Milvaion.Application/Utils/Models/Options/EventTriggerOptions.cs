namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// The event trigger service: polling, mail, queue and file triggers, and flow triggers.
/// </summary>
public class EventTriggerOptions : BackgroundServiceOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:EventTriggers";

    /// <summary>
    /// How often an instance looks for triggers that are due, in seconds. Default: 5.
    /// </summary>
    public int TickSeconds { get; set; } = 5;

    /// <summary>
    /// How long an instance holds a trigger it works on, in seconds; it renews the hold while it works. A trigger of an
    /// instance that stopped is taken over after this long. Default: 60.
    /// </summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>
    /// Most polling, mail and file checks an instance runs at a time. Default: 8.
    /// </summary>
    public int MaxConcurrentChecks { get; set; } = 8;

    /// <summary>
    /// Most queue triggers an instance consumes from at a time. Default: 20.
    /// </summary>
    public int MaxQueueTriggersPerInstance { get; set; } = 20;

    /// <summary>
    /// Most flow triggers that may follow each other: a run this many led to starts no other. Default: 5.
    /// </summary>
    public int MaxFlowDepth { get; set; } = 5;

    /// <summary>
    /// How many days the events a trigger handled are kept after they were last seen. A file still there after this
    /// long, without being seen in between, would fire again. Default: 30.
    /// </summary>
    public int EventRetentionDays { get; set; } = 30;

    /// <summary>
    /// Whether triggers may reach loopback and private addresses (a broker or mail server in the same network, for
    /// example). Link-local addresses, where cloud metadata services are, are never reached. Default: false.
    /// </summary>
    public bool AllowPrivateAddresses { get; set; }

    /// <summary>
    /// Largest HTTP answer a polling trigger reads, in bytes. Default: 1 MB.
    /// </summary>
    public int MaxResponseBytes { get; set; } = 1024 * 1024;
}
