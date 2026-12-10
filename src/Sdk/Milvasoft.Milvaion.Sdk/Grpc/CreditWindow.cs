namespace Milvasoft.Milvaion.Sdk.Grpc;

/// <summary>
/// Flow control of the gRPC worker gateway: how many jobs may still be dispatched on a stream. The worker grants one
/// credit per free slot; every dispatched job uses one. The server never dispatches without a credit, so a worker is
/// never sent more jobs than it can run.
/// </summary>
/// <remarks>Thread-safe. The server keeps one per stream; the worker keeps one for the slots it has offered.</remarks>
public sealed class CreditWindow
{
    private readonly Lock _lock = new();
    private readonly int _limit;
    private int _available;
    private TaskCompletionSource _changed = NewSignal();

    /// <summary>
    /// Initializes a new instance of the <see cref="CreditWindow"/> class.
    /// </summary>
    /// <param name="limit">Most credits that may be outstanding; grants above it are capped. Protects the server from a
    /// worker that grants without bound.</param>
    public CreditWindow(int limit = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        _limit = limit;
    }

    /// <summary>
    /// Credits that may be used now.
    /// </summary>
    public int Available
    {
        get
        {
            lock (_lock)
                return _available;
        }
    }

    /// <summary>
    /// Adds credits. Negative or zero grants are ignored.
    /// </summary>
    /// <returns>The credits available afterwards.</returns>
    public int Grant(int credits)
    {
        if (credits <= 0)
            return Available;

        lock (_lock)
        {
            _available = (int)Math.Min((long)_available + credits, _limit);

            Signal();

            return _available;
        }
    }

    /// <summary>
    /// Takes up to <paramref name="max"/> credits.
    /// </summary>
    /// <returns>Credits taken: 0 when none are available.</returns>
    public int TryTake(int max)
    {
        if (max <= 0)
            return 0;

        lock (_lock)
        {
            var taken = Math.Min(max, _available);

            _available -= taken;

            return taken;
        }
    }

    /// <summary>
    /// Gives back credits that were taken but not used, for example jobs that could not be dispatched.
    /// </summary>
    public void Return(int credits) => Grant(credits);

    /// <summary>
    /// Sets the available credits, for example from the Hello of a new stream.
    /// </summary>
    public void Reset(int credits)
    {
        lock (_lock)
        {
            _available = Math.Clamp(credits, 0, _limit);

            Signal();
        }
    }

    /// <summary>
    /// Completes when at least one credit is available.
    /// </summary>
    public Task WaitAsync(CancellationToken cancellationToken)
    {
        Task changed;

        lock (_lock)
        {
            if (_available > 0)
                return Task.CompletedTask;

            changed = _changed.Task;
        }

        return WaitForCreditAsync(changed, cancellationToken);
    }

    private async Task WaitForCreditAsync(Task changed, CancellationToken cancellationToken)
    {
        while (true)
        {
            await changed.WaitAsync(cancellationToken);

            lock (_lock)
            {
                if (_available > 0)
                    return;

                changed = _changed.Task;
            }
        }
    }

    // Under the lock.
    private void Signal()
    {
        var changed = _changed;

        _changed = NewSignal();

        changed.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>
/// Delays between reconnection attempts: exponential, capped, with full jitter so that the workers of an API that
/// restarts do not all reconnect at the same moment.
/// </summary>
public sealed class ReconnectBackoff
{
    private readonly TimeSpan _initial;
    private readonly TimeSpan _max;
    private readonly Func<double> _random;
    private int _attempt;

    /// <summary>
    /// Initializes a new instance of the <see cref="ReconnectBackoff"/> class.
    /// </summary>
    /// <param name="initial">Ceiling of the first delay.</param>
    /// <param name="max">Ceiling of every delay.</param>
    /// <param name="random">Source of values in [0, 1); <see cref="Random.Shared"/> when null. Tests pass a fixed one.</param>
    public ReconnectBackoff(TimeSpan initial, TimeSpan max, Func<double> random = null)
    {
        _initial = initial <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(100) : initial;
        _max = max < _initial ? _initial : max;
        _random = random ?? Random.Shared.NextDouble;
    }

    /// <summary>
    /// Failed attempts since the last success.
    /// </summary>
    public int Attempt => _attempt;

    /// <summary>
    /// Ceiling of the next delay: initial × 2^attempt, at most the maximum.
    /// </summary>
    public TimeSpan NextCeiling
    {
        get
        {
            var factor = Math.Pow(2, Math.Min(_attempt, 30));
            var ticks = Math.Min(_initial.Ticks * factor, _max.Ticks);

            return TimeSpan.FromTicks((long)ticks);
        }
    }

    /// <summary>
    /// The delay before the next attempt, and counts the attempt. At least a tenth of the ceiling, so a reconnect loop never spins.
    /// </summary>
    public TimeSpan Next()
    {
        var ceiling = NextCeiling;

        _attempt++;

        var fraction = Math.Clamp(_random(), 0, 1);

        return TimeSpan.FromTicks(Math.Max(ceiling.Ticks / 10, (long)(ceiling.Ticks * fraction)));
    }

    /// <summary>
    /// Starts over after a connection that worked.
    /// </summary>
    public void Reset() => _attempt = 0;
}
