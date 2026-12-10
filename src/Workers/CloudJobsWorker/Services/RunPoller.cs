using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace CloudJobsWorker.Services;

/// <summary>
/// Where a remote run is.
/// </summary>
public enum RunPhase
{
    /// <summary>Not finished yet (queued, starting, running, stopping).</summary>
    Running,

    /// <summary>Finished successfully.</summary>
    Succeeded,

    /// <summary>Finished unsuccessfully (failed, cancelled, timed out on the remote side).</summary>
    Failed
}

/// <summary>
/// One reading of a remote run's status.
/// </summary>
/// <param name="Phase">Running, succeeded or failed.</param>
/// <param name="State">The provider's own state name, for example RUNNING or SUCCEEDED.</param>
/// <param name="Message">Why it failed, or other detail the provider gives.</param>
/// <param name="Details">Provider-specific details to put into the job result.</param>
public sealed record RunStatus(RunPhase Phase, string State, string Message = null, IReadOnlyDictionary<string, object> Details = null);

/// <summary>
/// How long and how often a run is polled.
/// </summary>
public sealed class PollSettings
{
    /// <summary>Pause between two status reads.</summary>
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Longest wait; zero or less waits without limit (the job's own execution timeout still applies).</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Stops the remote run when the wait times out.</summary>
    public bool CancelRemoteOnTimeout { get; init; } = true;

    /// <summary>Status reads that may fail in a row (network, throttling) before the job gives up.</summary>
    public int MaxConsecutiveErrors { get; init; } = 5;

    /// <summary>How often an unchanged state is logged again, so a long run still shows progress.</summary>
    public TimeSpan ProgressLogInterval { get; init; } = TimeSpan.FromMinutes(5);
}

/// <summary>
/// The remote run finished unsuccessfully. Not retried: a retry would start another run.
/// </summary>
public class RemoteRunFailedException(string run, RunStatus status)
    : PermanentJobException($"{run} ended in state {status.State}{(string.IsNullOrWhiteSpace(status.Message) ? "" : $": {status.Message}")}")
{
    /// <summary>The final status.</summary>
    public RunStatus Status { get; } = status;
}

/// <summary>
/// The remote run did not finish within the job's wait timeout.
/// </summary>
public class RemoteRunTimeoutException(string run, TimeSpan timeout, RunStatus lastStatus, bool cancelled)
    : PermanentJobException($"{run} did not finish within {RunPoller.Describe(timeout)} (last state {lastStatus?.State ?? "unknown"}){(cancelled ? "; the run was asked to stop" : "; the run was left running")}.")
{
    /// <summary>The last status read.</summary>
    public RunStatus LastStatus { get; } = lastStatus;

    /// <summary>Whether the remote run was asked to stop.</summary>
    public bool Cancelled { get; } = cancelled;
}

/// <summary>
/// The shared "start, poll until terminal, map the outcome" loop of every cloud job.
/// </summary>
public static class RunPoller
{
    private static readonly TimeSpan _cancelGrace = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Reads the run's status every <see cref="PollSettings.Interval"/> until it succeeds, fails or the wait times out, logging
    /// each change of state. On job cancellation or timeout the remote run is asked to stop through <paramref name="cancelRemote"/>.
    /// </summary>
    /// <param name="run">Label of the run for messages, for example "Glue job run jr_123".</param>
    /// <param name="getStatus">Reads the current status.</param>
    /// <param name="settings">Interval and timeout.</param>
    /// <param name="log">Information log, normally the job log.</param>
    /// <param name="warn">Warning log, normally the job log.</param>
    /// <param name="cancelRemote">Stops the remote run; null when the provider cannot.</param>
    /// <param name="cancellationToken">The job's cancellation token.</param>
    /// <param name="time">Clock and timers; the system's by default.</param>
    /// <returns>The successful final status.</returns>
    /// <exception cref="RemoteRunFailedException">The run failed.</exception>
    /// <exception cref="RemoteRunTimeoutException">The run did not finish in time.</exception>
    /// <exception cref="OperationCanceledException">The job was cancelled.</exception>
    public static async Task<RunStatus> WaitAsync(string run,
                                                  Func<CancellationToken, Task<RunStatus>> getStatus,
                                                  PollSettings settings,
                                                  Action<string> log,
                                                  Action<string> warn,
                                                  Func<CancellationToken, Task> cancelRemote,
                                                  CancellationToken cancellationToken,
                                                  TimeProvider time = null)
    {
        ArgumentNullException.ThrowIfNull(getStatus);
        ArgumentNullException.ThrowIfNull(settings);

        time ??= TimeProvider.System;
        log ??= _ => { };
        warn ??= log;

        var started = time.GetTimestamp();
        var lastLogged = started;
        RunStatus last = null;
        var errors = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                RunStatus status = null;

                try
                {
                    status = await getStatus(cancellationToken);
                    errors = 0;
                }
                catch (Exception ex) when (ex is not OperationCanceledException and not PermanentJobException)
                {
                    errors++;

                    if (errors >= Math.Max(1, settings.MaxConsecutiveErrors))
                        throw new InvalidOperationException($"Could not read the status of {run} {errors} time(s) in a row: {ex.Message}", ex);

                    warn($"Could not read the status of {run} ({errors}/{settings.MaxConsecutiveErrors}): {ex.Message}");
                }

                var elapsed = time.GetElapsedTime(started);

                if (status != null)
                {
                    if (status.Phase != RunPhase.Running)
                        log($"{run}: {status.State} after {Describe(elapsed)}");
                    else if (last == null || status.State != last.State || time.GetElapsedTime(lastLogged) >= settings.ProgressLogInterval)
                    {
                        log($"{run}: {status.State} ({Describe(elapsed)} elapsed){(string.IsNullOrWhiteSpace(status.Message) ? "" : $" - {status.Message}")}");
                        lastLogged = time.GetTimestamp();
                    }

                    last = status;

                    if (status.Phase == RunPhase.Succeeded)
                        return status;

                    if (status.Phase == RunPhase.Failed)
                        throw new RemoteRunFailedException(run, status);
                }

                if (settings.Timeout > TimeSpan.Zero && elapsed >= settings.Timeout)
                {
                    var cancelled = settings.CancelRemoteOnTimeout && await TryCancelAsync(run, cancelRemote, log, warn);

                    throw new RemoteRunTimeoutException(run, settings.Timeout, last, cancelled);
                }

                var delay = settings.Interval;

                if (settings.Timeout > TimeSpan.Zero && settings.Timeout - elapsed < delay)
                    delay = settings.Timeout - elapsed;

                if (delay > TimeSpan.Zero)
                    await Task.Delay(delay, time, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            warn($"Job cancelled while waiting for {run}");
            await TryCancelAsync(run, cancelRemote, log, warn);
            throw;
        }
    }

    /// <summary>
    /// "1h 5m", "3m 20s" or "12s".
    /// </summary>
    public static string Describe(TimeSpan span)
    {
        if (span.TotalHours >= 1)
            return $"{(int)span.TotalHours}h {span.Minutes}m";

        if (span.TotalMinutes >= 1)
            return $"{span.Minutes}m {span.Seconds}s";

        return $"{Math.Max(0, (int)Math.Round(span.TotalSeconds))}s";
    }

    private static async Task<bool> TryCancelAsync(string run, Func<CancellationToken, Task> cancelRemote, Action<string> log, Action<string> warn)
    {
        if (cancelRemote == null)
        {
            warn($"{run} cannot be stopped from here and keeps running");
            return false;
        }

        // The job's own token is already cancelled, so stopping gets a short time of its own.
        using var grace = new CancellationTokenSource(_cancelGrace);

        try
        {
            await cancelRemote(grace.Token);
            log($"Asked {run} to stop");
            return true;
        }
        catch (Exception ex)
        {
            warn($"Could not stop {run}: {ex.Message}");
            return false;
        }
    }
}
