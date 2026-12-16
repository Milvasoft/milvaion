using Milvaion.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;

namespace Milvaion.Application.Execution;

/// <summary>
/// The durable state of occurrences: checkpoints and suspensions that workers report, events that resume them, and the
/// service that sends them again. See docs/githubdocs/WORKER-PROTOCOL.md, "Durable execution".
/// </summary>
public interface IDurableExecution
{
    /// <summary>
    /// Stores the checkpoints and suspensions of a batch of status updates, in the order they arrived, before the statuses
    /// are applied. Returns the updates to leave out: those of a run that already suspended or was resumed since. An update
    /// of a worker that does not know durable execution, for an occurrence that was resumed, is turned into a failure.
    /// </summary>
    Task<IReadOnlySet<JobStatusUpdateMessage>> RecordAsync(IReadOnlyList<JobStatusUpdateMessage> messages, CancellationToken cancellationToken);

    /// <summary>
    /// Gives an event to the suspended occurrences of the project that wait for it, and keeps it a short while for waits
    /// being reported right now. Returns how many occurrences got it.
    /// </summary>
    Task<int> DeliverEventAsync(int projectId, string name, string correlation, string payload, CancellationToken cancellationToken);

    /// <summary>
    /// Sends the suspended occurrences whose timer is due or whose event arrived. Returns how many were sent.
    /// </summary>
    Task<int> ResumeDueAsync(int batchSize, CancellationToken cancellationToken);

    /// <summary>
    /// Ends the suspension of a cancelled occurrence, so it is not resumed.
    /// </summary>
    Task CancelAsync(Guid occurrenceId, CancellationToken cancellationToken);

    /// <summary>
    /// The checkpoints and the suspension of an occurrence, or null if its code made no durable call.
    /// </summary>
    Task<DurableTimelineDto> GetTimelineAsync(Guid occurrenceId, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the events kept longer than <see cref="DurableRules.EventRetention"/>.
    /// </summary>
    Task<int> CleanupEventsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The durable timeline of an occurrence, for its detail page.
/// </summary>
public record DurableTimelineDto
{
    public Guid OccurrenceId { get; init; }
    public int Attempt { get; init; }
    public int Resume { get; init; }
    public bool Suspended { get; init; }
    public DateTime? SuspendedUntil { get; init; }
    public string WaitEvent { get; init; }
    public string WaitCorrelation { get; init; }
    public List<DurableCheckpoint> Checkpoints { get; init; } = [];
}

/// <summary>
/// How status updates and events change a durable state. Pure, so it is tested without a database.
/// </summary>
public static class DurableRules
{
    /// <summary>
    /// The exception an occurrence fails with when a worker without durable execution picked up its resume.
    /// </summary>
    public const string OldWorkerError = "[PERMANENT FAILURE] The occurrence was suspended by durable code, and its resume was picked up by a worker that does not support durable execution, which ran the job again from the start. Update the worker SDK on every instance of this worker.";

    /// <summary>
    /// The exception an occurrence fails with when its worker suspended it without sending the job message back.
    /// </summary>
    public const string NoJobError = "[PERMANENT FAILURE] The worker suspended the occurrence without sending its job message, so it cannot be resumed. Update the worker SDK.";

    /// <summary>
    /// An event received this long before a wait started is still given to it: the worker's clock and the time it takes to
    /// report the wait.
    /// </summary>
    public static readonly TimeSpan EventGrace = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long received events are kept for waits that are being reported.
    /// </summary>
    public static readonly TimeSpan EventRetention = TimeSpan.FromHours(1);

    /// <summary>
    /// How the checkpoints are stored.
    /// </summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// What to do with a status update.
    /// </summary>
    public enum Verdict
    {
        /// <summary>
        /// Apply it.
        /// </summary>
        Apply,

        /// <summary>
        /// Leave it out: its run already suspended, or a later run started.
        /// </summary>
        Stale,

        /// <summary>
        /// A worker without durable execution ran the resumed occurrence.
        /// </summary>
        OldWorker,
    }

    /// <summary>
    /// Judges an update against the state of its occurrence. <paramref name="state"/> is null when the occurrence has none.
    /// </summary>
    public static Verdict Judge(DurableState state, JobStatusUpdateMessage message)
    {
        if (state == null || (message.Attempt ?? 0) != state.Attempt)
            return Verdict.Apply;

        if (state.Resume > 0 && message.Resume == null)
            return Verdict.OldWorker;

        var run = message.Resume ?? 0;

        if (run < state.Resume)
            return Verdict.Stale;

        // The run is over once it suspended; a heartbeat or a late update of it must not undo the suspension.
        if (state.SuspendedRun == run && message.Status != JobOccurrenceStatus.Suspended)
            return Verdict.Stale;

        return Verdict.Apply;
    }

    /// <summary>
    /// Turns an update of a worker without durable execution into the failure of the occurrence.
    /// </summary>
    public static void FailAsOldWorker(JobStatusUpdateMessage message, DateTime now) => Fail(message, OldWorkerError, now);

    /// <summary>
    /// Turns an update into a failure with <paramref name="error"/>.
    /// </summary>
    public static void Fail(JobStatusUpdateMessage message, string error, DateTime now)
    {
        message.Status = JobOccurrenceStatus.Failed;
        message.Exception = error;
        message.Result = null;
        message.EndTime ??= now;
        message.Durable = null;
    }

    /// <summary>
    /// Starts the state over for a new attempt of a workflow step.
    /// </summary>
    public static void Reset(DurableState state, int attempt, DateTime now)
    {
        state.Attempt = attempt;
        state.Resume = 0;
        state.SuspendedRun = null;
        state.SuspendedUntil = null;
        state.WaitEvent = null;
        state.WaitCorrelation = null;
        state.WaitSeq = null;
        state.Job = null;
        state.Checkpoints = "[]";
        state.UpdatedAt = now;
    }

    public static List<DurableCheckpoint> Read(DurableState state)
        => string.IsNullOrEmpty(state?.Checkpoints) ? [] : JsonSerializer.Deserialize<List<DurableCheckpoint>>(state.Checkpoints, Json) ?? [];

    public static void Write(DurableState state, List<DurableCheckpoint> checkpoints)
        => state.Checkpoints = JsonSerializer.Serialize(checkpoints.OrderBy(c => c.Seq).ToList(), Json);

    /// <summary>
    /// Adds what a worker reported. The first report of a position wins, except that a call that was open (a timer, a wait)
    /// may be closed by a later report of the same call. Returns whether anything changed.
    /// </summary>
    public static bool Merge(List<DurableCheckpoint> checkpoints, IEnumerable<DurableCheckpoint> reported)
    {
        var changed = false;

        foreach (var incoming in reported ?? [])
        {
            if (incoming == null || incoming.Seq < 0 || incoming.Seq >= DurableProtocol.MaxCheckpoints || string.IsNullOrEmpty(incoming.Name))
                continue;

            if (incoming.Result?.Length > DurableProtocol.MaxResultLength)
                continue;

            var index = checkpoints.FindIndex(c => c.Seq == incoming.Seq);

            if (index < 0)
            {
                checkpoints.Add(Normalize(incoming));
                changed = true;
                continue;
            }

            var existing = checkpoints[index];

            if (!existing.Done && incoming.Done && existing.Kind == incoming.Kind && string.Equals(existing.Name, incoming.Name, StringComparison.Ordinal))
            {
                checkpoints[index] = Normalize(incoming);
                changed = true;
            }
        }

        if (changed)
            checkpoints.Sort((a, b) => a.Seq.CompareTo(b.Seq));

        return changed;
    }

    /// <summary>
    /// Records the suspension a worker reported. Returns the open wait for an event, if that is what the occurrence waits for.
    /// </summary>
    public static DurableCheckpoint Suspend(DurableState state, List<DurableCheckpoint> checkpoints, DurableReport report, int run, DateTime now)
    {
        state.SuspendedRun = run;
        state.SuspendedUntil = report.SuspendUntil?.ToUniversalTime() ?? now;
        state.WaitEvent = null;
        state.WaitCorrelation = null;
        state.WaitSeq = null;
        state.UpdatedAt = now;

        if (report.WaitSeq is not { } waitSeq || checkpoints.Find(c => c.Seq == waitSeq) is not { Kind: DurableCheckpointKind.Event } wait)
            return null;

        state.WaitEvent = wait.Name;
        state.WaitCorrelation = wait.Correlation;
        state.WaitSeq = waitSeq;

        // The event arrived while the worker was still reporting the wait.
        if (wait.Done)
        {
            state.SuspendedUntil = now;
            return null;
        }

        return wait;
    }

    /// <summary>
    /// Gives an event to the wait the state is suspended at. False if it waits for nothing, for another event, or got one
    /// already (a duplicate).
    /// </summary>
    public static bool Deliver(DurableState state, List<DurableCheckpoint> checkpoints, string name, string correlation, string payload, DateTime now)
    {
        if (state.SuspendedRun == null || state.WaitSeq == null || !string.Equals(state.WaitEvent, name, StringComparison.Ordinal))
            return false;

        if (state.WaitCorrelation != null && !string.Equals(state.WaitCorrelation, correlation, StringComparison.Ordinal))
            return false;

        var wait = checkpoints.Find(c => c.Seq == state.WaitSeq);

        if (wait == null || wait.Done || wait.Kind != DurableCheckpointKind.Event)
            return false;

        wait.Done = true;
        wait.TimedOut = false;
        wait.Result = payload;
        wait.DoneAt = now;

        state.SuspendedUntil = now;
        state.UpdatedAt = now;

        return true;
    }

    /// <summary>
    /// The earliest time an event may have been received to count for <paramref name="wait"/>: a little before the wait
    /// started, but after the last event the same code took for an earlier wait of that name.
    /// </summary>
    public static DateTime EventsSince(List<DurableCheckpoint> checkpoints, DurableCheckpoint wait)
    {
        var since = wait.CreatedAt.ToUniversalTime() - EventGrace;

        foreach (var earlier in checkpoints.Where(c => c.Seq < wait.Seq && c.Kind == DurableCheckpointKind.Event && c.Done && !c.TimedOut && c.DoneAt != null && c.Name == wait.Name))
        {
            var taken = earlier.DoneAt.Value.ToUniversalTime().AddTicks(1);

            if (taken > since)
                since = taken;
        }

        return since;
    }

    /// <summary>
    /// Prepares a suspended state to be sent again: a wait whose deadline passed times out. Returns the job message, with
    /// the durable state of the next run in it.
    /// </summary>
    public static System.Text.Json.Nodes.JsonObject ResumeMessage(DurableState state, List<DurableCheckpoint> checkpoints, DateTime now)
    {
        if (state.WaitSeq is { } waitSeq && checkpoints.Find(c => c.Seq == waitSeq) is { Done: false } wait && wait.Until <= now)
        {
            wait.Done = true;
            wait.TimedOut = true;
            wait.DoneAt = now;
        }

        if (System.Text.Json.Nodes.JsonNode.Parse(state.Job) is not System.Text.Json.Nodes.JsonObject job)
            throw new InvalidOperationException("The stored job message is not a JSON object.");

        foreach (var key in job.Select(p => p.Key).Where(k => string.Equals(k, "durable", StringComparison.OrdinalIgnoreCase)).ToList())
            job.Remove(key);

        job["durable"] = JsonSerializer.SerializeToNode(new DurableJobState
        {
            Resume = state.Resume + 1,
            Checkpoints = checkpoints,
        }, Json);

        return job;
    }

    private static DurableCheckpoint Normalize(DurableCheckpoint checkpoint)
    {
        checkpoint.CreatedAt = DateTime.SpecifyKind(checkpoint.CreatedAt.ToUniversalTime(), DateTimeKind.Utc);

        if (checkpoint.Until is { } until)
            checkpoint.Until = until.ToUniversalTime();

        if (checkpoint.DoneAt is { } doneAt)
            checkpoint.DoneAt = doneAt.ToUniversalTime();

        return checkpoint;
    }
}
