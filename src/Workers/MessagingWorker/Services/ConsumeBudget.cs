using MessagingWorker.Jobs;
using MessagingWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace MessagingWorker.Services;

/// <summary>
/// Keeps a consume-batch job within its limits: message count, total wait, idle time and result size.
/// </summary>
public sealed class ConsumeBudget
{
    private readonly TimeProvider _time;
    private readonly long _started;
    private long _lastActivity;

    /// <summary>
    /// Limits of the job, already capped by the worker's options.
    /// </summary>
    public ConsumeBudget(int maxMessages, TimeSpan maxWait, TimeSpan idleTimeout, long maxBytes, TimeProvider time = null)
    {
        MaxMessages = maxMessages;
        MaxWait = maxWait;
        IdleTimeout = idleTimeout;
        MaxBytes = maxBytes;
        _time = time ?? TimeProvider.System;
        _started = _lastActivity = _time.GetTimestamp();
    }

    /// <summary>
    /// The budget of a job, its own limits capped by the worker's.
    /// </summary>
    /// <exception cref="PermanentJobException">A limit is not positive.</exception>
    public static ConsumeBudget For(ConsumeBatchJobDataBase data, MessagingWorkerOptions options, TimeProvider time = null)
    {
        if (data.MaxMessages < 1)
            throw new PermanentJobException("MaxMessages must be at least 1.");

        if (data.MaxWaitSeconds < 1)
            throw new PermanentJobException("MaxWaitSeconds must be at least 1.");

        if (data.IdleTimeoutSeconds < 0)
            throw new PermanentJobException("IdleTimeoutSeconds cannot be negative.");

        return new ConsumeBudget(Math.Min(data.MaxMessages, options.MaxConsumeMessages),
                                 TimeSpan.FromSeconds(Math.Min(data.MaxWaitSeconds, options.MaxConsumeWaitSeconds)),
                                 TimeSpan.FromSeconds(data.IdleTimeoutSeconds),
                                 options.MaxConsumeResultBytes,
                                 time);
    }

    /// <summary>Most messages to return.</summary>
    public int MaxMessages { get; }

    /// <summary>Longest total wait.</summary>
    public TimeSpan MaxWait { get; }

    /// <summary>Longest wait without a message; zero for none.</summary>
    public TimeSpan IdleTimeout { get; }

    /// <summary>Most body bytes to return.</summary>
    public long MaxBytes { get; }

    /// <summary>Messages accepted so far.</summary>
    public int Count { get; private set; }

    /// <summary>Body bytes accepted so far.</summary>
    public long Bytes { get; private set; }

    /// <summary>Whether a message was turned away because of the size limit.</summary>
    public bool Truncated { get; private set; }

    /// <summary>
    /// While true the idle timeout does not count, for example until a Kafka consumer has its partitions. Setting it to false
    /// starts the idle time anew.
    /// </summary>
    public bool IdlePaused
    {
        get;
        set
        {
            if (field && !value)
                _lastActivity = _time.GetTimestamp();

            field = value;
        }
    }

    /// <summary>Messages still wanted.</summary>
    public int Remaining => Math.Max(0, MaxMessages - Count);

    /// <summary>
    /// Takes a message of this size if it fits. The first message is always taken, so a single large message still gets through.
    /// </summary>
    public bool TryAccept(long bytes)
    {
        if (Count >= MaxMessages)
            return false;

        if (Count > 0 && Bytes + bytes > MaxBytes)
        {
            Truncated = true;
            return false;
        }

        Count++;
        Bytes += bytes;
        _lastActivity = _time.GetTimestamp();

        return true;
    }

    /// <summary>
    /// Why reading should stop now, or null to go on.
    /// </summary>
    public string StopReason()
    {
        if (Truncated)
            return "ResultSize";

        if (Count >= MaxMessages)
            return "MaxMessages";

        if (_time.GetElapsedTime(_started) >= MaxWait)
            return Count == 0 ? "Empty" : "MaxWait";

        if (IdleTimeout > TimeSpan.Zero && !IdlePaused && _time.GetElapsedTime(_lastActivity) >= IdleTimeout)
            return Count == 0 ? "Empty" : "Idle";

        return null;
    }

    /// <summary>
    /// How long the next receive call may wait: the time left of the total and idle budgets, at most <paramref name="cap"/>.
    /// </summary>
    public TimeSpan NextWait(TimeSpan cap)
    {
        var left = MaxWait - _time.GetElapsedTime(_started);

        if (IdleTimeout > TimeSpan.Zero && !IdlePaused)
        {
            var idleLeft = IdleTimeout - _time.GetElapsedTime(_lastActivity);

            if (idleLeft < left)
                left = idleLeft;
        }

        if (left > cap)
            left = cap;

        return left < TimeSpan.Zero ? TimeSpan.Zero : left;
    }
}
