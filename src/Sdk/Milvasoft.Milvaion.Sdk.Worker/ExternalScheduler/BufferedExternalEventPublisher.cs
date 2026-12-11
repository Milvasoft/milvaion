using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Threading.Channels;

namespace Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;

/// <summary>
/// Non-blocking publisher for the Quartz.NET and Hangfire integrations.
/// <para>
/// <see cref="Enqueue"/> puts an event into a bounded in-memory buffer and returns at once; it never waits for the broker.
/// One background loop sends the events in the order they were enqueued. When the broker is unreachable, the loop moves
/// waiting events into a local durable outbox (SQLite) and tries again every <see cref="MilvaionExternalSchedulerOptions.RetryIntervalSeconds"/>;
/// when the broker is back, it sends the outbox first, oldest first, then continues with new events.
/// A full buffer or outbox drops the oldest events and logs how many were dropped.
/// </para>
/// </summary>
public sealed class BufferedExternalEventPublisher : IAsyncDisposable
{
    private const int _outboxBatchSize = 200;
    private static readonly TimeSpan _dropWarningInterval = TimeSpan.FromSeconds(10);

    private readonly IExternalEventTransport _transport;
    private readonly IMilvaLogger _logger;
    private readonly Channel<ExternalEvent> _buffer;
    private readonly ExternalEventOutbox _outbox;
    private readonly TimeSpan _retryInterval;
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _startLock = new();
    private Task _loop;
    private ExternalEvent _held;
    private long _dropped;
    private long _droppedReported;
    private DateTime _lastDropWarning = DateTime.MinValue;
    private bool _disposed;

    /// <summary>
    /// Creates the publisher with the transport of <c>Worker:Transport:Type</c> (the worker gateway for Http and Grpc,
    /// RabbitMQ otherwise) and, when enabled, a durable outbox under
    /// <see cref="MilvaionExternalSchedulerOptions.OutboxPath"/> (or <c>Worker:OfflineResilience:LocalStoragePath</c>).
    /// </summary>
    public BufferedExternalEventPublisher(WorkerOptions workerOptions, IMilvaLogger logger)
        : this(workerOptions, CreateTransport(workerOptions, logger), CreateOutbox(workerOptions, logger), logger)
    {
    }

    /// <summary>
    /// Creates the publisher with the given transport and outbox (<see langword="null"/> keeps events in memory only).
    /// </summary>
    public BufferedExternalEventPublisher(WorkerOptions workerOptions, IExternalEventTransport transport, ExternalEventOutbox outbox, IMilvaLogger logger)
    {
        var options = workerOptions?.ExternalScheduler ?? new MilvaionExternalSchedulerOptions();

        _transport = transport;
        _outbox = outbox;
        _logger = logger;
        _retryInterval = TimeSpan.FromSeconds(Math.Max(0.05, options.RetryIntervalSeconds));

        _buffer = Channel.CreateBounded<ExternalEvent>(new BoundedChannelOptions(Math.Max(1, options.BufferCapacity))
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        }, _ => Interlocked.Increment(ref _dropped));

        // Events left from an earlier run go out as soon as the broker answers.
        try
        {
            if (_outbox != null && _outbox.Count() > 0)
                EnsureStarted();
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "[Milvaion] Could not read the external event outbox");
        }
    }

    /// <summary>
    /// Number of events dropped because the buffer or the outbox was full.
    /// </summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>
    /// Number of events waiting in memory (not yet sent and not yet in the outbox).
    /// </summary>
    public int BufferedCount => _buffer.Reader.CanCount ? _buffer.Reader.Count : 0;

    /// <summary>
    /// Number of events waiting in the durable outbox.
    /// </summary>
    public long OutboxCount => _outbox?.Count() ?? 0;

    /// <summary>
    /// Queues an event for sending. Never blocks and never throws because of the broker.
    /// </summary>
    public void Enqueue(string queue, byte[] body)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(body);

        if (_disposed)
            return;

        EnsureStarted();

        _buffer.Writer.TryWrite(new ExternalEvent(queue, body));

        WarnAboutDrops();
    }

    private void EnsureStarted()
    {
        if (_loop != null)
            return;

        lock (_startLock)
        {
            _loop ??= Task.Run(() => RunAsync(_stopping.Token));
        }
    }

    private async Task RunAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var progressed = await PumpOnceAsync(stoppingToken);

                WarnAboutDrops();

                if (progressed)
                    continue;

                if (HasBacklog())
                {
                    // The broker is unreachable: keep events safe on disk, then wait before the next try.
                    MoveBufferToOutbox();
                    await Task.Delay(_retryInterval, stoppingToken);
                }
                else
                {
                    await _buffer.Reader.WaitToReadAsync(stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger?.Error(ex, "[Milvaion] External event publisher loop error; retrying");

                try
                {
                    await Task.Delay(_retryInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Sends what it can, oldest first. Returns <see langword="true"/> when at least one event was sent and nothing failed.
    /// </summary>
    private async Task<bool> PumpOnceAsync(CancellationToken cancellationToken)
    {
        // 1. The outbox holds the oldest events; they go first.
        if (_outbox != null)
        {
            var stored = _outbox.Peek(_outboxBatchSize);

            if (stored.Count > 0)
            {
                foreach (var e in stored)
                {
                    if (!await TrySendAsync(e.Queue, e.Body, cancellationToken))
                        return false;

                    _outbox.Remove(e.Id);
                }

                _logger?.Information("[Milvaion] Sent {Count} buffered external scheduler events", stored.Count);

                return true;
            }
        }

        // 2. Memory-only mode: an event that failed earlier is retried before anything newer.
        if (_held != null)
        {
            if (!await TrySendAsync(_held.Queue, _held.Body, cancellationToken))
                return false;

            _held = null;

            return true;
        }

        // 3. New events.
        var sent = false;

        while (_buffer.Reader.TryRead(out var next))
        {
            if (!await TrySendAsync(next.Queue, next.Body, cancellationToken))
            {
                if (_outbox != null)
                    AppendToOutbox([next]);
                else
                    _held = next;

                return false;
            }

            sent = true;
        }

        return sent;
    }

    private async Task<bool> TrySendAsync(string queue, byte[] body, CancellationToken cancellationToken)
    {
        try
        {
            await _transport.PublishAsync(queue, body, cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger?.Warning("[Milvaion] Broker unreachable, external scheduler events are kept and sent later ({Error})", ex.Message);
            return false;
        }
    }

    private bool HasBacklog() => _held != null || (_buffer.Reader.CanCount && _buffer.Reader.Count > 0) || (_outbox != null && _outbox.Count() > 0);

    private void MoveBufferToOutbox()
    {
        if (_outbox == null)
            return;

        var batch = new List<ExternalEvent>();

        while (_buffer.Reader.TryRead(out var e))
            batch.Add(e);

        AppendToOutbox(batch);
    }

    private void AppendToOutbox(IReadOnlyList<ExternalEvent> events)
    {
        var dropped = _outbox.Append(events);

        if (dropped > 0)
            Interlocked.Add(ref _dropped, dropped);
    }

    private void WarnAboutDrops()
    {
        var dropped = Interlocked.Read(ref _dropped);
        var reported = Interlocked.Read(ref _droppedReported);

        if (dropped == reported || DateTime.UtcNow - _lastDropWarning < _dropWarningInterval)
            return;

        _lastDropWarning = DateTime.UtcNow;
        Interlocked.Exchange(ref _droppedReported, dropped);

        _logger?.Warning("[Milvaion] External scheduler event buffer full: dropped {NewlyDropped} oldest events ({TotalDropped} in total). Raise Worker:ExternalScheduler:BufferCapacity or MaxOutboxSize, or restore the broker.", dropped - reported, dropped);
    }

    /// <summary>
    /// Waits until every event enqueued so far was sent, or until <paramref name="timeout"/> passes. For tests and shutdown.
    /// </summary>
    public async Task<bool> FlushAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (!HasBacklog())
                return true;

            await Task.Delay(50);
        }

        return !HasBacklog();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;

        // Give a reachable broker a moment to take what is left.
        if (_loop != null)
            await FlushAsync(TimeSpan.FromSeconds(2));

        await _stopping.CancelAsync();

        if (_loop != null)
        {
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch
            {
                // Stopping anyway.
            }
        }

        // Whatever is still in memory goes to disk, to be sent by the next start.
        try
        {
            if (_outbox != null)
            {
                var rest = new List<ExternalEvent>();

                if (_held != null)
                    rest.Add(_held);

                while (_buffer.Reader.TryRead(out var e))
                    rest.Add(e);

                AppendToOutbox(rest);
            }
            else if (_held != null || BufferedCount > 0)
            {
                _logger?.Warning("[Milvaion] {Count} external scheduler events were not sent before shutdown and are lost (durable outbox is off)", BufferedCount + (_held != null ? 1 : 0));
            }
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "[Milvaion] Could not store unsent external scheduler events at shutdown");
        }

        await _transport.DisposeAsync();

        _stopping.Dispose();
    }

    // Without a broker (Http or Grpc workers) the events go through the API's worker gateway.
    private static IExternalEventTransport CreateTransport(WorkerOptions workerOptions, IMilvaLogger logger)
        => workerOptions?.UsesGateway == true
            ? new GatewayExternalEventTransport(workerOptions, logger)
            : new RabbitMqExternalEventTransport(workerOptions, logger);

    private static ExternalEventOutbox CreateOutbox(WorkerOptions workerOptions, IMilvaLogger logger)
    {
        var options = workerOptions?.ExternalScheduler ?? new MilvaionExternalSchedulerOptions();

        if (!options.DurableOutbox)
            return null;

        var folder = options.OutboxPath;

        if (string.IsNullOrWhiteSpace(folder))
            folder = workerOptions?.OfflineResilience?.LocalStoragePath ?? "./worker_data";

        var workerId = string.Concat((workerOptions?.WorkerId ?? "default").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

        try
        {
            return new ExternalEventOutbox(Path.Combine(folder, $"external_events_{workerId}.db"), options.MaxOutboxSize);
        }
        catch (Exception ex)
        {
            logger?.Error(ex, "[Milvaion] Could not open the external event outbox in {Folder}; unsent events are kept in memory only", folder);
            return null;
        }
    }
}
