using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// Consumes the stream of one queue, database or WebSocket trigger while this instance holds its lease. A message is acknowledged once its run
/// was created (or its condition was false) and given back when it could not be; so a message is never lost, and a
/// message delivered again after a crash starts no second run when the broker gives it an id.
/// </summary>
public sealed class QueueTriggerRunner(EventTriggerFirer firer,
                                      EventTriggerStore store,
                                      QueueConsumerFactory consumers,
                                      TimeProvider timeProvider,
                                      ILogger<QueueTriggerRunner> logger)
{
    private static readonly TimeSpan _receiveWait = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _busyWait = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Consumes until <paramref name="cancellationToken"/> is cancelled (the lease was lost, the settings changed or the
    /// trigger was turned off) or the queue cannot be read.
    /// </summary>
    /// <returns>Why it stopped, when it stopped by itself; null when it was cancelled.</returns>
    public async Task<string> RunAsync(WorkflowTrigger trigger, string instanceId, CancellationToken cancellationToken)
    {
        IStreamTriggerConfig config;

        try
        {
            config = ReadConfig(trigger);
        }
        catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
        {
            return await FailAsync(trigger, instanceId, $"The settings cannot be read: {ex.Message}");
        }

        IQueueTriggerConsumer consumer;

        try
        {
            consumer = await consumers.CreateAsync(trigger, config, cancellationToken);
        }
        catch (EventTriggerException ex)
        {
            return await FailAsync(trigger, instanceId, ex.Message);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }

        await using (consumer)
        {
            await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Checked = true }, CancellationToken.None);

            var position = consumer.Position;
            string problem = null;

            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    var free = config.MaxConcurrentRuns - await store.ActiveRunsAsync(trigger.Id, cancellationToken);

                    if (free <= 0)
                    {
                        await Task.Delay(_busyWait, cancellationToken);
                        continue;
                    }

                    var max = config.Mode == "batch" ? config.BatchSize : Math.Min(free, config.BatchSize);
                    var messages = await consumer.ReceiveAsync(max, _receiveWait, cancellationToken);

                    if (messages.Count == 0)
                    {
                        // A source that reconnects by itself tells why it receives nothing; kept while it lasts.
                        if (consumer.Problem != problem)
                        {
                            problem = consumer.Problem;
                            await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = problem }, CancellationToken.None);
                        }

                        await SavePositionAsync(trigger, consumer, instanceId, ref position);
                        continue;
                    }

                    problem = null;

                    var stop = config.Mode == "batch"
                        ? await HandleBatchAsync(trigger, config, consumer, messages, instanceId, cancellationToken)
                        : await HandleEachAsync(trigger, config, consumer, messages, instanceId, cancellationToken);

                    await SavePositionAsync(trigger, consumer, instanceId, ref position);

                    if (stop)
                        await Task.Delay(_busyWait * 5, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return null;
            }
            catch (EventTriggerException ex)
            {
                return await FailAsync(trigger, instanceId, ex.Message);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Queue trigger {TriggerId} stopped", trigger.Id);
                return await FailAsync(trigger, instanceId, $"The queue could not be read: {ex.Message}");
            }
        }

        return null;
    }

    /// <summary>
    /// The settings of a trigger that reads a stream, by its kind.
    /// </summary>
    /// <exception cref="FormatException">They cannot be read.</exception>
    public static IStreamTriggerConfig ReadConfig(WorkflowTrigger trigger) => trigger.Kind switch
    {
        WorkflowTriggerKind.Database => EventTriggerConfig.Read<DatabaseTriggerConfig>(trigger.Config),
        WorkflowTriggerKind.WebSocket => EventTriggerConfig.Read<WebSocketTriggerConfig>(trigger.Config),
        WorkflowTriggerKind.Queue => EventTriggerConfig.Read<QueueTriggerConfig>(trigger.Config),
        _ => throw new FormatException($"A {trigger.Kind} trigger does not read a stream."),
    };

    /// <summary>
    /// Keeps the position of a source that has one (the LSN of a database) as the trigger's watermark when it moved.
    /// </summary>
    private Task SavePositionAsync(WorkflowTrigger trigger, IQueueTriggerConsumer consumer, string instanceId, ref string position)
    {
        var current = consumer.Position;

        if (current == null || current == position)
            return Task.CompletedTask;

        position = current;

        return store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Checked = false, ClearError = false, SetWatermark = true, Watermark = current }, CancellationToken.None);
    }

    /// <summary>
    /// The key of a batch: the same messages delivered again are the same batch.
    /// </summary>
    public static string BatchKey(IReadOnlyList<QueueMessage> messages)
    {
        if (messages.Any(m => m.Id == null))
            return null;

        var ids = string.Join('\n', messages.Select(m => m.Id).Order(StringComparer.Ordinal));

        return $"batch:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ids)))}";
    }

    private async Task<bool> HandleEachAsync(WorkflowTrigger trigger, IStreamTriggerConfig config, IQueueTriggerConsumer consumer, IReadOnlyList<QueueMessage> messages, string instanceId, CancellationToken cancellationToken)
    {
        var receivedAt = timeProvider.GetUtcNow().UtcDateTime;
        string error = null;
        var given = false;

        foreach (var message in messages)
        {
            // After one could not be handled the rest are given back in order, so a rate limit does not reorder them.
            if (given)
            {
                await consumer.NackAsync(message, CancellationToken.None);
                continue;
            }

            var result = await firer.FireAsync(trigger, (EventTriggerConfig)config, QueueConsumerFactory.ToEvent(message, config, receivedAt), message.Key, depth: 0, cancellationToken);

            if (result.IsHandled)
            {
                await consumer.AckAsync(message, CancellationToken.None);
            }
            else
            {
                error = result.Error;
                given = true;
                await consumer.NackAsync(message, CancellationToken.None);
            }
        }

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = error }, CancellationToken.None);

        return given;
    }

    private async Task<bool> HandleBatchAsync(WorkflowTrigger trigger, IStreamTriggerConfig config, IQueueTriggerConsumer consumer, IReadOnlyList<QueueMessage> messages, string instanceId, CancellationToken cancellationToken)
    {
        var receivedAt = timeProvider.GetUtcNow().UtcDateTime;
        var result = await firer.FireAsync(trigger, (EventTriggerConfig)config, QueueConsumerFactory.ToBatchEvent(messages, config, receivedAt), BatchKey(messages), depth: 0, cancellationToken);

        foreach (var message in messages)
        {
            if (result.IsHandled)
                await consumer.AckAsync(message, CancellationToken.None);
            else
                await consumer.NackAsync(message, CancellationToken.None);
        }

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = result.Error }, CancellationToken.None);

        return !result.IsHandled;
    }

    private async Task<string> FailAsync(WorkflowTrigger trigger, string instanceId, string error)
    {
        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = error }, CancellationToken.None);

        return error;
    }
}
