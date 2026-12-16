using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.Durable;

/// <summary>
/// The durable calls of one run of an occurrence: replays what earlier runs recorded, records what this run does, and
/// suspends the occurrence when it has to wait.
/// </summary>
/// <remarks>
/// Durable calls are numbered in the order the code makes them. On a replay the call at a position must be the same kind
/// and name as the one recorded there, or the run fails with <see cref="NonDeterministicReplayException"/>.
/// </remarks>
internal sealed class DurableRuntime
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<int, DurableCheckpoint> _history = [];
    private readonly List<DurableCheckpoint> _recorded = [];
    private readonly Func<DurableCheckpoint, CancellationToken, Task> _publish;
    private readonly Func<DateTime> _clock;
    private int _next;
    private int _busy;

    /// <param name="state">What earlier runs recorded; null for the first run.</param>
    /// <param name="publish">Reports a finished checkpoint to the API right away, so a crash does not lose it.</param>
    /// <param name="clock">The current time (UTC); for tests.</param>
    public DurableRuntime(DurableJobState state, Func<DurableCheckpoint, CancellationToken, Task> publish = null, Func<DateTime> clock = null)
    {
        if (state != null && state.Version > DurableProtocol.Version)
            throw new PermanentJobException($"The occurrence was suspended with durable protocol version {state.Version}, and this worker speaks version {DurableProtocol.Version}. Upgrade the worker SDK.");

        foreach (var checkpoint in state?.Checkpoints ?? [])
            _history[checkpoint.Seq] = checkpoint;

        Resume = state?.Resume ?? 0;
        _publish = publish;
        _clock = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// How often the occurrence was resumed before this run.
    /// </summary>
    public int Resume { get; }

    /// <summary>
    /// Set once the code has to wait: when to resume at the latest, and the position of the event wait, if it is one.
    /// </summary>
    public (DateTime Until, int? WaitSeq)? Suspension { get; private set; }

    /// <summary>
    /// The checkpoints this run recorded or finished.
    /// </summary>
    public IReadOnlyList<DurableCheckpoint> Recorded => _recorded;

    /// <summary>
    /// The report of a suspended run, or null if the run did not suspend.
    /// </summary>
    public DurableReport BuildReport()
    {
        if (Suspension is not { } suspension)
            return null;

        return new DurableReport
        {
            Checkpoints = [.. _recorded],
            SuspendUntil = suspension.Until,
            WaitSeq = suspension.WaitSeq,
        };
    }

    public async Task<T> StepAsync<T>(string name, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ValidateName(name, "step");

        using var _ = Enter();

        var seq = _next;

        if (_history.TryGetValue(seq, out var recorded) && recorded.Done)
        {
            Match(recorded, DurableCheckpointKind.Step, name, seq);

            _next++;

            try
            {
                return string.IsNullOrEmpty(recorded.Result) ? default : JsonSerializer.Deserialize<T>(recorded.Result, Json);
            }
            catch (JsonException ex)
            {
                throw new NonDeterministicReplayException($"The recorded result of step '{name}' (position {seq}) cannot be read as {typeof(T).Name}: {ex.Message}");
            }
        }

        if (recorded != null)
            Match(recorded, DurableCheckpointKind.Step, name, seq);

        CheckRoom(seq);

        var startedAt = _clock();
        var result = await action(cancellationToken);
        var json = JsonSerializer.Serialize(result, Json);

        if (json.Length > DurableProtocol.MaxResultLength)
            throw new PermanentJobException($"The result of step '{name}' is {json.Length} characters as JSON; a step may record at most {DurableProtocol.MaxResultLength}. Store large data elsewhere (files, the key/value store) and return a reference.");

        var checkpoint = new DurableCheckpoint
        {
            Seq = seq,
            Kind = DurableCheckpointKind.Step,
            Name = name,
            Result = json,
            Done = true,
            CreatedAt = startedAt,
            DoneAt = _clock(),
        };

        _next++;

        await RecordAsync(checkpoint, publish: true, cancellationToken);

        return result;
    }

    public async Task SleepAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (duration < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(duration), "A sleep cannot be negative.");

        using var _ = Enter();

        var seq = _next;
        var now = _clock();

        if (_history.TryGetValue(seq, out var recorded))
        {
            Match(recorded, DurableCheckpointKind.Sleep, "sleep", seq);

            if (recorded.Done || recorded.Until <= now)
            {
                _next++;

                if (!recorded.Done)
                    await RecordAsync(Finished(recorded, now), publish: true, cancellationToken);

                return;
            }

            // Sent again before the timer was due, for example after a crash: wait for the rest of it.
            Suspend(recorded.Until.Value, null, $"Sleeping until {recorded.Until:O}.");
        }

        CheckRoom(seq);

        var until = now + duration;

        if (duration <= DurableProtocol.InlineSleepLimit)
        {
            await Task.Delay(duration, cancellationToken);

            _next++;

            await RecordAsync(new DurableCheckpoint { Seq = seq, Kind = DurableCheckpointKind.Sleep, Name = "sleep", Until = until, Done = true, CreatedAt = now, DoneAt = _clock() }, publish: true, cancellationToken);

            return;
        }

        await RecordAsync(new DurableCheckpoint { Seq = seq, Kind = DurableCheckpointKind.Sleep, Name = "sleep", Until = until, CreatedAt = now }, publish: false, cancellationToken);

        Suspend(until, null, $"Sleeping until {until:O}.");
    }

    public async Task<DurableEvent> WaitForEventAsync(string eventName, TimeSpan timeout, string correlation, CancellationToken cancellationToken)
    {
        ValidateName(eventName, "event");

        if (timeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(timeout), "The timeout must be positive.");

        if (correlation?.Length > 200)
            throw new ArgumentException("A correlation is at most 200 characters.", nameof(correlation));

        using var _ = Enter();

        var seq = _next;
        var now = _clock();

        if (_history.TryGetValue(seq, out var recorded))
        {
            Match(recorded, DurableCheckpointKind.Event, eventName, seq);

            if (recorded.Done)
            {
                _next++;

                return new DurableEvent(eventName, !recorded.TimedOut, recorded.TimedOut ? null : recorded.Result);
            }

            if (recorded.Until <= now)
            {
                _next++;

                var timedOut = Finished(recorded, now);
                timedOut.TimedOut = true;

                await RecordAsync(timedOut, publish: true, cancellationToken);

                return new DurableEvent(eventName, false, null);
            }

            Suspend(recorded.Until.Value, seq, $"Waiting for event '{eventName}' until {recorded.Until:O}.");
        }

        CheckRoom(seq);

        var until = now + timeout;

        await RecordAsync(new DurableCheckpoint { Seq = seq, Kind = DurableCheckpointKind.Event, Name = eventName, Correlation = correlation, Until = until, CreatedAt = now }, publish: false, cancellationToken);

        Suspend(until, seq, $"Waiting for event '{eventName}' until {until:O}.");

        return null;
    }

    private async Task RecordAsync(DurableCheckpoint checkpoint, bool publish, CancellationToken cancellationToken)
    {
        _history[checkpoint.Seq] = checkpoint;
        _recorded.Add(checkpoint);

        if (publish && _publish != null)
            await _publish(checkpoint, cancellationToken);
    }

    private static DurableCheckpoint Finished(DurableCheckpoint checkpoint, DateTime now) => new()
    {
        Seq = checkpoint.Seq,
        Kind = checkpoint.Kind,
        Name = checkpoint.Name,
        Correlation = checkpoint.Correlation,
        Until = checkpoint.Until,
        Result = checkpoint.Result,
        Done = true,
        CreatedAt = checkpoint.CreatedAt,
        DoneAt = now,
    };

    private void Suspend(DateTime until, int? waitSeq, string reason)
    {
        Suspension = (until, waitSeq);

        throw new JobSuspendedException(until, reason);
    }

    /// <summary>
    /// Durable calls run one at a time, and none after the run suspended: the code that swallowed the suspension is told
    /// again.
    /// </summary>
    private Releaser Enter()
    {
        if (Suspension is { } suspension)
            throw new JobSuspendedException(suspension.Until, "The occurrence is suspended; durable calls are not possible until it is resumed.");

        if (Interlocked.Exchange(ref _busy, 1) == 1)
            throw new InvalidOperationException("Durable calls must not run in parallel: await each one before the next, so every replay makes them in the same order.");

        return new Releaser(this);
    }

    private static void CheckRoom(int seq)
    {
        if (seq >= DurableProtocol.MaxCheckpoints)
            throw new PermanentJobException($"An occurrence may make at most {DurableProtocol.MaxCheckpoints} durable calls. Split the work into several jobs or workflow steps.");
    }

    private static void ValidateName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException($"A durable {what} needs a name.", nameof(name));

        if (name.Length > 100)
            throw new ArgumentException($"A durable {what} name is at most 100 characters.", nameof(name));
    }

    private static void Match(DurableCheckpoint recorded, DurableCheckpointKind kind, string name, int seq)
    {
        if (recorded.Kind == kind && string.Equals(recorded.Name, name, StringComparison.Ordinal))
            return;

        throw new NonDeterministicReplayException($"Durable replay does not match at position {seq}: the code called {Describe(kind, name)}, but the occurrence recorded {Describe(recorded.Kind, recorded.Name)} there. "
                                                  + "The code between durable calls must take the same path on every replay: read the clock, random numbers and outside data inside a step, and do not reorder, rename or remove steps of occurrences that are still suspended.");
    }

    private static string Describe(DurableCheckpointKind kind, string name) => kind switch
    {
        DurableCheckpointKind.Step => $"step '{name}'",
        DurableCheckpointKind.Sleep => "a sleep",
        _ => $"a wait for event '{name}'",
    };

    private readonly struct Releaser(DurableRuntime runtime) : IDisposable
    {
        public void Dispose()
        {
            Interlocked.Exchange(ref runtime._busy, 0);
        }
    }
}
