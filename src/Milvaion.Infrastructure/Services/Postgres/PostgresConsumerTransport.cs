using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Messaging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Collections.Concurrent;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Consumes queues of the PostgreSQL transport. Any number of instances may consume the same queue.
/// </summary>
public sealed class PostgresConsumerTransport(PostgresMessageQueue queue,
                                              PostgresSignalBus signals,
                                              IOptions<PostgresTransportOptions> options,
                                              ILoggerFactory loggerFactory) : IMessageConsumerTransport
{
    /// <inheritdoc/>
    public string Name => "Postgres";

    /// <inheritdoc/>
    public async Task<IMessageConsumer> StartConsumerAsync(ConsumerSubscription subscription, Func<IMessageDelivery, Task> handler, CancellationToken cancellationToken)
    {
        // Fails fast when the database does not answer, so the caller's reconnect loop backs off and alerts.
        await queue.DeclareAsync([subscription.Queue], cancellationToken);

        var consumer = new PostgresMessageConsumer(queue, subscription, handler, options.Value, loggerFactory.CreateMilvaLogger<PostgresMessageConsumer>());

        await consumer.StartAsync(signals, cancellationToken);

        return consumer;
    }
}

/// <summary>
/// Claims messages and hands them to the handler one at a time. Unsettled messages are kept alive by renewing their leases.
/// </summary>
internal sealed class PostgresMessageConsumer(PostgresMessageQueue queue,
                                              ConsumerSubscription subscription,
                                              Func<IMessageDelivery, Task> handler,
                                              PostgresTransportOptions options,
                                              IMilvaLogger logger) : IMessageConsumer
{
    private const int _maxClaim = 200;

    private readonly ConcurrentDictionary<long, PostgresMessage> _held = new();
    private readonly Guid _consumerId = Guid.CreateVersion7();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly TaskCompletionSource _died = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stopClaiming = new();
    private readonly CancellationTokenSource _stopRenewing = new();
    private IAsyncDisposable _subscription;
    private Task _claiming = Task.CompletedTask;
    private Task _renewing = Task.CompletedTask;
    private int _disposed;

    /// <inheritdoc/>
    public Task Completion => _died.Task;

    private TimeSpan PollInterval => TimeSpan.FromMilliseconds(Math.Max(50, options.PollIntervalMs));

    public async Task StartAsync(PostgresSignalBus signals, CancellationToken cancellationToken)
    {
        _subscription = await signals.SubscribeAsync(PostgresMessageQueue.ChannelName, payload =>
        {
            if (payload == null || payload == subscription.Queue)
                Wake();
        }, cancellationToken);

        await ReportAsync(cancellationToken);

        _claiming = Task.Run(() => ClaimLoopAsync(cancellationToken), CancellationToken.None);
        _renewing = Task.Run(RenewLoopAsync, CancellationToken.None);

        logger.Information("{Service} consuming from PostgreSQL queue {Queue}. Max unsettled: {Prefetch}", subscription.ServiceName, subscription.Queue, subscription.Prefetch);
    }

    private async Task ClaimLoopAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _stopClaiming.Token);
        var token = linked.Token;

        try
        {
            while (!token.IsCancellationRequested)
            {
                var free = Math.Max(1, (int)subscription.Prefetch) - _held.Count;

                if (free <= 0)
                {
                    await _wake.WaitAsync(PollInterval, token);
                    continue;
                }

                // Not cancelled: a claim that commits while its caller gives up would stay leased until the lease expires.
                var messages = await queue.ClaimAsync(subscription.Queue, Math.Min(free, _maxClaim), CancellationToken.None);

                foreach (var message in messages)
                    _held[message.Id] = message;

                foreach (var message in messages)
                {
                    // The rest is given back when the consumer is disposed.
                    if (token.IsCancellationRequested)
                        return;

                    try
                    {
                        await handler(new PostgresDelivery(this, message));
                    }
                    catch (Exception ex)
                    {
                        logger.Error(ex, "Error in {Service} consumer handler. MessageId: {MessageId}", subscription.ServiceName, message.Id);
                    }
                }

                if (messages.Count == 0)
                    await _wake.WaitAsync(PollInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopping: pending messages can still be settled until the consumer is disposed.
        }
        catch (Exception ex)
        {
            logger.Error(ex, "{Service} PostgreSQL consumer stopped", subscription.ServiceName);
            _died.TrySetResult();
        }
    }

    private async Task RenewLoopAsync()
    {
        using var timer = new PeriodicTimer(queue.Lease / 3);

        try
        {
            while (await timer.WaitForNextTickAsync(_stopRenewing.Token))
            {
                await ReportAsync(_stopRenewing.Token);

                var held = _held.Values.ToList();

                if (held.Count == 0)
                    continue;

                try
                {
                    var renewed = await queue.RenewAsync(held, _stopRenewing.Token);

                    // Messages settled meanwhile are not losses, so only those still held afterwards count.
                    if (renewed < held.Count(m => _held.ContainsKey(m.Id)))
                        logger.Warning("{Service} lost the lease of some messages of {Queue}. They will be delivered again.", subscription.ServiceName, subscription.Queue);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.Warning(ex, "{Service} could not renew its message leases", subscription.ServiceName);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    // Only feeds the consumer count on the Monitoring page.
    private async Task ReportAsync(CancellationToken cancellationToken)
    {
        try
        {
            await queue.ReportConsumerAsync(_consumerId, subscription.Queue, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.Debug(ex, "{Service} could not report its consumer", subscription.ServiceName);
        }
    }

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // A wake-up is already pending.
        }
    }

    internal async Task AckAsync(PostgresMessage message, CancellationToken cancellationToken)
    {
        if (!await queue.AckAsync(message, cancellationToken))
            logger.Warning("Message {Id} of {Queue} was settled after its lease had been lost. It is delivered again.", message.Id, message.Queue);

        Release(message);
    }

    internal async Task NackAsync(PostgresMessage message, bool requeue, CancellationToken cancellationToken)
    {
        if (requeue)
            await queue.RequeueAsync([message], PollInterval, cancellationToken);
        else
            await queue.DeadLetterAsync(message, "Rejected", cancellationToken);

        Release(message);
    }

    private void Release(PostgresMessage message)
    {
        _held.TryRemove(KeyValuePair.Create(message.Id, message));

        Wake();
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        await _stopClaiming.CancelAsync();
        await _claiming;

        await _stopRenewing.CancelAsync();
        await _renewing;

        if (_subscription != null)
            await _subscription.DisposeAsync();

        try
        {
            await queue.RemoveConsumerAsync(_consumerId, CancellationToken.None);

            var held = _held.Values.ToList();

            if (held.Count > 0)
                await queue.RequeueAsync(held, TimeSpan.Zero, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.Warning(ex, "{Service} could not give its messages back. They are delivered again when their leases expire.", subscription.ServiceName);
        }
    }
}

/// <summary>
/// A message of the PostgreSQL transport.
/// </summary>
internal sealed class PostgresDelivery(PostgresMessageConsumer consumer, PostgresMessage message) : IMessageDelivery
{
    public ReadOnlyMemory<byte> Body => message.Body;

    public string MessageId => message.MessageId;

    public string CorrelationId => message.CorrelationId;

    public IDictionary<string, object> Headers => message.Headers;

    public ulong DeliveryTag => (ulong)message.Id;

    public Task AckAsync(CancellationToken cancellationToken) => consumer.AckAsync(message, cancellationToken);

    public Task NackAsync(bool requeue, CancellationToken cancellationToken) => consumer.NackAsync(message, requeue, cancellationToken);
}
