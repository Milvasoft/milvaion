using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvasoft.Milvaion.Sdk.Domain.JsonModels;

/// <summary>
/// The durable execution protocol between workers and the API. See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
/// </summary>
public static class DurableProtocol
{
    /// <summary>
    /// The version this SDK speaks. A worker refuses a durable state of a later version.
    /// </summary>
    public const int Version = 1;

    /// <summary>
    /// The longest result one step may record, as JSON.
    /// </summary>
    public const int MaxResultLength = 256 * 1024;

    /// <summary>
    /// The most checkpoints one occurrence may record.
    /// </summary>
    public const int MaxCheckpoints = 1000;

    /// <summary>
    /// Sleeps up to this long wait in the worker; longer ones suspend the occurrence.
    /// </summary>
    public static readonly TimeSpan InlineSleepLimit = TimeSpan.FromSeconds(10);
}

/// <summary>
/// What a durable call recorded.
/// </summary>
public enum DurableCheckpointKind
{
    /// <summary>
    /// <c>StepAsync</c>: a piece of work that ran once; its result is replayed.
    /// </summary>
    Step = 0,

    /// <summary>
    /// <c>SleepAsync</c>: a timer.
    /// </summary>
    Sleep = 1,

    /// <summary>
    /// <c>WaitForEventAsync</c>: an event the code waits for, with a deadline.
    /// </summary>
    Event = 2,
}

/// <summary>
/// One durable call of an occurrence, in the order the code made them.
/// </summary>
public class DurableCheckpoint
{
    /// <summary>
    /// The position of the call: 0 for the first durable call of the job, 1 for the next, and so on.
    /// </summary>
    public int Seq { get; set; }

    /// <summary>
    /// What kind of call it was.
    /// </summary>
    public DurableCheckpointKind Kind { get; set; }

    /// <summary>
    /// The step name, "sleep" for a timer, or the event name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// The step's result, or the event's payload, as JSON. Null for timers and for events that did not arrive.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Result { get; set; }

    /// <summary>
    /// When a timer is due, or when a wait for an event gives up.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? Until { get; set; }

    /// <summary>
    /// For an event: only an event with this correlation counts. Null takes any.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Correlation { get; set; }

    /// <summary>
    /// The call is over: the step finished, the timer fired, the event arrived or the wait timed out.
    /// </summary>
    public bool Done { get; set; }

    /// <summary>
    /// For an event: the wait ended at its deadline without the event.
    /// </summary>
    public bool TimedOut { get; set; }

    /// <summary>
    /// When the call started (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When the call ended (UTC).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? DoneAt { get; set; }
}

/// <summary>
/// The durable state the API puts into the job message of a resumed occurrence.
/// </summary>
public class DurableJobState
{
    /// <summary>
    /// The protocol version, see <see cref="DurableProtocol.Version"/>.
    /// </summary>
    public int Version { get; set; } = DurableProtocol.Version;

    /// <summary>
    /// How often the occurrence was resumed: 1 for the first resume. Status updates of this run carry it.
    /// </summary>
    public int Resume { get; set; }

    /// <summary>
    /// Every durable call recorded so far, by <see cref="DurableCheckpoint.Seq"/>.
    /// </summary>
    public List<DurableCheckpoint> Checkpoints { get; set; } = [];
}

/// <summary>
/// What a worker reports about durable code in a status update.
/// </summary>
public class DurableReport
{
    /// <summary>
    /// The protocol version the worker speaks.
    /// </summary>
    public int Version { get; set; } = DurableProtocol.Version;

    /// <summary>
    /// Checkpoints recorded since the run started. The API keeps the first one it gets for each position.
    /// </summary>
    public List<DurableCheckpoint> Checkpoints { get; set; } = [];

    /// <summary>
    /// With a Suspended status: when to send the occurrence again at the latest.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTime? SuspendUntil { get; set; }

    /// <summary>
    /// With a Suspended status, when the code waits for an event: the position of that wait. The event's name and
    /// correlation are in its checkpoint.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? WaitSeq { get; set; }

    /// <summary>
    /// With a Suspended status: the job message the worker received, unchanged except for <c>durable</c>. The API sends it
    /// again to resume the occurrence.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode Job { get; set; }
}
