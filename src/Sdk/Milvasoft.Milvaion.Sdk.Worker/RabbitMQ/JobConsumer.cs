using Microsoft.Extensions.DependencyInjection;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;

/// <summary>
/// Indicates how to handle the message after processing.
/// </summary>
internal enum MessageDisposition
{
    /// <summary>
    /// Acknowledge the message (success).
    /// </summary>
    Ack,

    /// <summary>
    /// Negative acknowledge (send to DLQ).
    /// </summary>
    Nack,

    /// <summary>
    /// Already handled (ACK already sent in Retry/DLQ flow).
    /// </summary>
    AlreadyHandled,

    /// <summary>
    /// Return the message to the queue (interrupted by worker shutdown).
    /// </summary>
    Requeue
}

/// <summary>
/// One job message received from the broker, independent of the transport.
/// </summary>
internal abstract class JobDelivery
{
    /// <summary>The job JSON.</summary>
    public abstract ReadOnlyMemory<byte> Body { get; }

    /// <summary>The occurrence id, or <see cref="Guid.Empty"/> when the message carries none.</summary>
    public abstract Guid CorrelationId { get; }

    /// <summary>Retries already made for this occurrence.</summary>
    public abstract int RetryCount { get; }

    /// <summary>Whether the broker reports that this message was delivered before.</summary>
    public abstract bool Redelivered { get; }
}

/// <summary>
/// A job message delivered by RabbitMQ.
/// </summary>
internal sealed class RabbitMQJobDelivery(BasicDeliverEventArgs ea) : JobDelivery
{
    public ulong DeliveryTag { get; } = ea.DeliveryTag;

    public override ReadOnlyMemory<byte> Body { get; } = ea.Body;

    public override Guid CorrelationId { get; } = JobConsumer.ParseCorrelationId(ea.BasicProperties);

    public override int RetryCount { get; } = JobConsumer.ParseRetryCount(ea.BasicProperties);

    public override bool Redelivered { get; } = ea.Redelivered;
}

/// <summary>
/// Background service that consumes jobs from RabbitMQ queue.
/// The job handling is transport independent; <see cref="Kafka.KafkaJobConsumer"/> reuses it for Kafka.
/// </summary>
public class JobConsumer : BackgroundService
{
    private protected readonly IServiceProvider _serviceProvider;
    private protected readonly IMilvaLogger _logger;
    private protected readonly WorkerOptions _options;
    private protected readonly Dictionary<string, JobConsumerConfig> _jobConfigs;
    private IConnection _connection;
    private IChannel _channel;
    private string _consumerTag;
    private protected readonly TimeSpan _shutdownTimeout;

    // Concurrency control
    private SemaphoreSlim _concurrencySemaphore;

    // Track running job count for graceful shutdown (not tasks, just count)
    private int _runningJobCount;

    // Channel thread-safety: IChannel is NOT thread-safe, serialize ACK/NACK/Publish operations
    private readonly SemaphoreSlim _channelLock = new(1, 1);

    // Offline resilience (optional - null if disabled)
    private protected readonly OutboxService _outboxService;

    // Heartbeat debounce: prevent flooding RabbitMQ with immediate heartbeats
    private DateTime _lastImmediateHeartbeat = DateTime.MinValue;
    private readonly Lock _heartbeatDebouncelock = new();

    public JobConsumer(IServiceProvider serviceProvider,
                       IOptions<WorkerOptions> options,
                       IOptions<JobConsumerOptions> jobConsumerOptions,
                       IMilvaLogger logger,
                       OutboxService outboxService = null)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _options = options.Value;
        // Case-insensitive like ResolveJob: a config miss on a job that does resolve would run it without its settings.
        _jobConfigs = new Dictionary<string, JobConsumerConfig>(jobConsumerOptions.Value ?? new Dictionary<string, JobConsumerConfig>(), StringComparer.OrdinalIgnoreCase);
        _outboxService = outboxService;
        _shutdownTimeout = serviceProvider.GetService<IOptions<HostOptions>>()?.Value.ShutdownTimeout ?? TimeSpan.FromSeconds(30);

        _logger.Debug("[JOBCONSUMER INIT] JobConsumerOptions.Value is null: {IsNull}", jobConsumerOptions.Value == null);
        _logger.Debug("[JOBCONSUMER INIT] Consumers count: {Count}", _jobConfigs.Count);
        _logger.Debug("[JOBCONSUMER INIT] OutboxService: {OutboxStatus}", _outboxService != null ? "Enabled" : "Disabled");

        foreach (var (jobName, config) in _jobConfigs)
            _logger.Debug("[JOBCONSUMER INIT]   - {JobName}: Timeout={Timeout}s", jobName, config.ExecutionTimeoutSeconds);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maxParallelJobs = _options.MaxParallelJobs;

        if (maxParallelJobs <= 0)
            throw new InvalidOperationException($"MaxParallelJobs must be greater than zero but was {maxParallelJobs}. Set Worker:MaxParallelJobs or the job consumer's MaxParallelJobs.");

        // +1 leaves room for heartbeats; clamped because a ushort overflow to 0 would be an invalid dispatch concurrency
        var dispatchConcurrency = (ushort)Math.Min(maxParallelJobs + 1, ushort.MaxValue);

        // Clamp to ushort.MaxValue (65535) to avoid overflow when casting to ushort for RabbitMQ QoS
        var prefetchCount = Math.Min(maxParallelJobs, ushort.MaxValue);

        _concurrencySemaphore = new SemaphoreSlim(maxParallelJobs, maxParallelJobs);

        // Generate queue name from routing patterns
        var queueSuffix = _options.RabbitMQ.RoutingKeyPattern.Replace("*", "wildcard").Replace("#", "all");
        var queueName = $"{WorkerConstant.Queues.Jobs}.{queueSuffix}";

        _logger?.Information("Worker {InstanceId} starting consumer for patterns [{Patterns}]. Queue: {QueueName}. MaxParallelJobs: {MaxParallel}, PrefetchCount: {Prefetch}", _options.InstanceId, _options.RabbitMQ.RoutingKeyPattern, queueName, maxParallelJobs, prefetchCount);

        try
        {
            // RabbitMQ connection with heartbeat for long-running jobs
            var factory = new ConnectionFactory
            {
                HostName = _options.RabbitMQ.Host,
                Port = _options.RabbitMQ.Port,
                UserName = _options.RabbitMQ.Username,
                Password = _options.RabbitMQ.Password,
                VirtualHost = _options.RabbitMQ.VirtualHost,
                AutomaticRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(10),
                // Heartbeat configuration for long-running jobs
                // Server sends heartbeat every 60s, client responds
                // If no response in 2x heartbeat interval, connection is considered dead
                RequestedHeartbeat = TimeSpan.FromSeconds(60),
                // Consumer dispatch concurrency - allows heartbeats to be processed
                // even when consumer callbacks are busy with long-running jobs
                ConsumerDispatchConcurrency = dispatchConcurrency
            };

            _connection = await factory.CreateConnectionAsync(stoppingToken);

            /*
             * With PublisherConfirms on (the default), publishes on this channel (retry/DLQ) await the
             * broker's ack, per https://www.rabbitmq.com/docs/publishers#data-safety.
             *
             * ConsumerDispatchConcurrency has to be repeated here even though the factory above already
             * sets it. A channel opened with an explicit options object does not end up with the factory's
             * value the way one opened without options does, and the difference is silent: jobs keep being
             * delivered, just one at a time, so a worker configured for 128 parallel jobs quietly runs them
             * in series. JobConsumer_ShouldHandleConcurrentJobs guards against this.
             */
            _channel = await _connection.CreateChannelAsync(_options.RabbitMQ.BuildChannelOptions(dispatchConcurrency),
                                                           stoppingToken);

            await _channel.ExchangeDeclareAsync(exchange: WorkerConstant.ExchangeName,
                                                type: "topic",
                                                durable: true,
                                                autoDelete: false,
                                                arguments: null,
                                                cancellationToken: stoppingToken);

            // Create DLX (Dead Letter Exchange)
            await _channel.ExchangeDeclareAsync(exchange: WorkerConstant.DeadLetterExchangeName,
                                                type: "direct",
                                                durable: true,
                                                autoDelete: false,
                                                arguments: null,
                                                cancellationToken: stoppingToken);

            // Create DLQ (Dead Letter Queue)
            await _channel.QueueDeclareAsync(queue: WorkerConstant.Queues.FailedOccurrences,
                                             durable: true,
                                             exclusive: false,
                                             autoDelete: false,
                                             arguments: _options.RabbitMQ.BuildQueueArguments(),
                                             cancellationToken: stoppingToken);

            // Bind DLQ to DLX
            await _channel.QueueBindAsync(queue: WorkerConstant.Queues.FailedOccurrences,
                                          exchange: WorkerConstant.DeadLetterExchangeName,
                                          routingKey: WorkerConstant.DeadLetterRoutingKey,
                                          arguments: null,
                                          cancellationToken: stoppingToken);

            // Worker queue with DLX settings
            var queueArgs = new Dictionary<string, object>
            {
                { "x-dead-letter-exchange", WorkerConstant.DeadLetterExchangeName },
                { "x-dead-letter-routing-key", WorkerConstant.DeadLetterRoutingKey }
            };

            await _channel.QueueDeclareAsync(queue: queueName,
                                             durable: true,
                                             exclusive: false,
                                             autoDelete: false,
                                             arguments: _options.RabbitMQ.BuildQueueArguments(queueArgs),
                                             cancellationToken: stoppingToken);

            await _channel.QueueBindAsync(queue: queueName,
                                          exchange: WorkerConstant.ExchangeName,
                                          routingKey: _options.RabbitMQ.RoutingKeyPattern,
                                          arguments: null,
                                          cancellationToken: stoppingToken);

            _logger?.Information("Worker {InstanceId} bound queue '{Queue}' to exchange '{Exchange}' with pattern '{Pattern}'", _options.InstanceId, queueName, WorkerConstant.ExchangeName, _options.RabbitMQ.RoutingKeyPattern);

            _logger?.Information("Worker {InstanceId} DLQ configured. DLX: {DLX}, DLQ: {DLQ}, RoutingKey: {RoutingKey}", _options.InstanceId, WorkerConstant.DeadLetterExchangeName, WorkerConstant.Queues.FailedOccurrences, WorkerConstant.DeadLetterRoutingKey);

            await _channel.BasicQosAsync(0, (ushort)prefetchCount, false, stoppingToken);

            _logger?.Information("Worker {InstanceId} connected. Queue: {Queue}, Patterns: [{Patterns}], MaxParallel: {MaxParallel}, PrefetchCount: {Prefetch}", _options.InstanceId, queueName, _options.RabbitMQ.RoutingKeyPattern, maxParallelJobs, prefetchCount);

            var consumer = new AsyncEventingBasicConsumer(_channel);

            consumer.ReceivedAsync += async (model, ea) =>
            {
                // No Task.Run needed - AsyncEventingBasicConsumer already dispatches async
                // Semaphore controls concurrency, ConsumerDispatchConcurrency allows heartbeats
                await ProcessMessageWithConcurrencyControlAsync(ea, stoppingToken);
            };

            _consumerTag = await _channel.BasicConsumeAsync(queue: queueName,
                                                            autoAck: false,
                                                            consumer: consumer,
                                                            cancellationToken: stoppingToken);

            _logger?.Information("Worker {InstanceId} is now consuming from queue '{Queue}'", _options.InstanceId, queueName);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            _logger?.Information("Worker {InstanceId} is shutting down, waiting for {Count} running jobs...", _options.InstanceId, _runningJobCount);

            await WaitForRunningJobsAsync();
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Fatal error in JobConsumer");
            throw;
        }
    }

    /// <inheritdoc/>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger?.Information("Worker {InstanceId} stopping...", _options.InstanceId);

        // Send final shutdown heartbeat to trigger immediate cleanup
        try
        {
            var statusPublisher = _serviceProvider.GetService<IStatusUpdatePublisher>();
            if (statusPublisher != null)
            {
                await statusPublisher.PublishShutdownHeartbeatAsync(cancellationToken);
                _logger?.Information("Shutdown heartbeat sent for worker {InstanceId}", _options.InstanceId);
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning(ex, "Failed to send shutdown heartbeat for {InstanceId}", _options.InstanceId);
        }

        // Order matters: running jobs have to settle their message (ACK, or requeue if interrupted) on this channel.
        await CancelConsumerAsync();

        await base.StopAsync(cancellationToken);

        await CloseConnectionAsync(cancellationToken);

        _logger?.Information("Worker {InstanceId} stopped", _options.InstanceId);
    }

    /// <summary>
    /// Stops new deliveries while keeping the channel open.
    /// </summary>
    private async Task CancelConsumerAsync()
    {
        if (_channel is not { IsOpen: true } || _consumerTag == null)
            return;

        using var lockCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            await _channelLock.WaitAsync(lockCts.Token);

            try
            {
                await _channel.BasicCancelAsync(_consumerTag, cancellationToken: lockCts.Token);
            }
            finally
            {
                _channelLock.Release();
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning(ex, "Worker {InstanceId} could not cancel its RabbitMQ consumer", _options.InstanceId);
        }
    }

    /// <summary>
    /// Acquires every concurrency slot, which means every job has finished, within one overall deadline.
    /// </summary>
    private async Task WaitForRunningJobsAsync()
    {
        using var timeoutCts = new CancellationTokenSource(_shutdownTimeout);

        try
        {
            for (var i = 0; i < _options.MaxParallelJobs; i++)
                await _concurrencySemaphore.WaitAsync(timeoutCts.Token);

            _logger?.Information("Worker {InstanceId} all jobs completed", _options.InstanceId);
        }
        catch (OperationCanceledException)
        {
            _logger?.Warning("Worker {InstanceId} gave up waiting for {Count} running job(s) after {Timeout}s. Their messages will be redelivered.", _options.InstanceId, _runningJobCount, _shutdownTimeout.TotalSeconds);
        }
    }

    private async Task CloseConnectionAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (_channel != null)
            {
                if (_channel.IsOpen)
                    await _channel.CloseAsync(cancellationToken);

                _channel.Dispose();
            }

            if (_connection != null)
            {
                if (_connection.IsOpen)
                    await _connection.CloseAsync(cancellationToken);

                _connection.Dispose();
            }
        }
        catch (Exception ex)
        {
            _logger?.Warning(ex, "Worker {InstanceId} failed to close its RabbitMQ connection cleanly", _options.InstanceId);
        }
    }

    /// <summary>
    /// Process message with semaphore-based concurrency control.
    /// No Task.Run needed - async I/O doesn't block threads.
    /// </summary>
    private async Task ProcessMessageWithConcurrencyControlAsync(BasicDeliverEventArgs ea, CancellationToken cancellationToken)
    {
        // Wait for available slot
        await _concurrencySemaphore.WaitAsync(cancellationToken);
        Interlocked.Increment(ref _runningJobCount);

        try
        {
            await ProcessMessageAsync(new RabbitMQJobDelivery(ea), cancellationToken);
        }
        finally
        {
            Interlocked.Decrement(ref _runningJobCount);
            _concurrencySemaphore.Release();
        }
    }

    private protected async Task ProcessMessageAsync(JobDelivery delivery, CancellationToken cancellationToken)
    {
        var correlationId = Guid.Empty;
        IMilvaLogger logger = null;
        Guid jobId = Guid.Empty;

        try
        {
            // Parse message
            var job = JsonSerializer.Deserialize<ScheduledJob>(delivery.Body.Span, ConstantJsonOptions.PropNameCaseInsensitive);
            jobId = job.Id;

            OccurrenceAttempt.Current = job.Attempt;

            // Status updates say which run of a durable occurrence they belong to: 0 for the first. The API also tells from it
            // that this worker knows durable execution.
            DurableStatus.Resume = job.Durable?.Resume ?? 0;

            // Create scope for DI services
            await using var scope = _serviceProvider.CreateAsyncScope();

            logger = scope.ServiceProvider.GetService<IMilvaLogger>();

            // Get CorrelationId from headers (safe parsing)
            correlationId = delivery.CorrelationId;

            // Get retry count from headers (safe parsing)
            var retryCount = delivery.RetryCount;

            logger?.Debug("Received job {JobId} (Type: {JobType}, CorrelationId: {CorrelationId}, RetryCount: {RetryCount})", job.Id, job.JobNameInWorker, correlationId, retryCount);

            // IDEMPOTENCY CHECK: Skip if job already finalized in local store
            if (_outboxService != null)
            {
                var isFinalized = await _outboxService.GetLocalStore().IsJobFinalizedAsync(correlationId, cancellationToken);

                logger?.Debug("[IDEMPOTENCY CHECK] Job {JobId} (CorrelationId: {CorrelationId}) - IsFinalized: {IsFinalized}", job.Id, correlationId, isFinalized);

                if (isFinalized)
                {
                    logger?.Debug("Job {JobId} (CorrelationId: {CorrelationId}) already finalized. Skipping redelivery and ACK-ing message.", job.Id, correlationId);

                    // ACK the message to prevent further redelivery (no cancellation)
                    await AckAsync(delivery, logger, job.Id);

                    return;
                }
            }

            // REDELIVERY DETECTION: Log warning if message was redelivered (worker may have crashed)
            if (delivery.Redelivered)
            {
                logger?.Warning("Job {JobId} redelivered (CorrelationId: {CorrelationId}). Previous execution may have crashed or timed out. Job will be re-executed from the beginning.", job.Id, correlationId);

                // Publish log to occurrence for visibility in UI
                if (_outboxService != null)
                {
                    try
                    {
                        await _outboxService.PublishStatusUpdateAsync(correlationId,
                                                                      job.Id,
                                                                      _options.WorkerId,
                                                                      _options.InstanceId,
                                                                      JobOccurrenceStatus.Running,
                                                                      startTime: DateTime.UtcNow,
                                                                      cancellationToken: CancellationToken.None);

                        var redeliveryLog = new OccurrenceLog
                        {
                            Timestamp = DateTime.UtcNow,
                            Level = "Warning",
                            Message = "⚠️ Job redelivered - previous execution may have crashed or timed out. Re-executing from the beginning.",
                            Data = new Dictionary<string, object>
                            {
                                ["Reason"] = "RabbitMQ redelivery detected",
                                ["WorkerId"] = _options.InstanceId
                            },
                            Category = "Redelivery"
                        };

                        await _outboxService.PublishLogAsync(correlationId, _options.InstanceId, redeliveryLog, CancellationToken.None);

                        // Flush redelivery logs immediately
                        var logPublisher = _serviceProvider.GetService<ILogPublisher>();
                        if (logPublisher != null)
                        {
                            try
                            {
                                await logPublisher.FlushAsync(CancellationToken.None);
                                logger?.Debug("Flushed redelivery logs (CorrelationId: {CorrelationId})", correlationId);
                            }
                            catch (Exception flushEx)
                            {
                                logger?.Warning(flushEx, "Failed to flush redelivery logs (non-critical)");
                            }
                        }

                        logger?.Debug("Redelivery log and status update published for CorrelationId {CorrelationId}", correlationId);
                    }
                    catch (Exception ex)
                    {
                        logger?.Warning(ex, "Failed to publish redelivery log and status update (non-critical)");
                    }
                }
            }

            // Process the job and get disposition
            var disposition = await ProcessJobAsync(job, correlationId, delivery, scope.ServiceProvider, retryCount, logger, cancellationToken);

            // Handle message based on disposition (no cancellation for ACK/NACK)
            switch (disposition)
            {
                case MessageDisposition.Ack:
                    await AckAsync(delivery, logger, job.Id);
                    break;

                case MessageDisposition.Nack:
                    await NackAsync(delivery, logger, correlationId);
                    break;

                case MessageDisposition.AlreadyHandled:
                    // ACK was already sent in Retry/DLQ flow - do nothing
                    logger?.Debug("Job {JobId} disposition: AlreadyHandled (ACK sent during Retry/DLQ flow)", job.Id);
                    break;

                case MessageDisposition.Requeue:
                    await NackAsync(delivery, logger, correlationId, requeue: true);
                    break;
            }
        }
        catch (JsonException jsonEx)
        {
            // Bad message format - NACK without requeue (send to DLQ)
            _logger?.Error(jsonEx, "Failed to deserialize message. Sending to DLQ.");
            await NackAsync(delivery, _logger, correlationId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // e.g. shutdown during a retry backoff: the message goes back to the queue, not to the DLQ
            await NackAsync(delivery, logger ?? _logger, correlationId, requeue: true);
        }
        catch (Exception ex)
        {
            var loggerToUse = logger ?? _logger;
            loggerToUse?.Error(ex, "Failed to process job {JobId} (OccurrenceId: {OccurrenceId}). NACK-ing message.", jobId, correlationId);
            await NackAsync(delivery, loggerToUse, correlationId);
        }
    }

    /// <summary>
    /// Settles a handled message. RabbitMQ: ACK.
    /// </summary>
    private protected virtual Task AckAsync(JobDelivery delivery, IMilvaLogger logger, Guid jobId)
        => SafeAckAsync(((RabbitMQJobDelivery)delivery).DeliveryTag, logger, jobId);

    /// <summary>
    /// Rejects a message. RabbitMQ: NACK, which dead-letters it, or returns it to the queue with <paramref name="requeue"/>.
    /// </summary>
    private protected virtual Task NackAsync(JobDelivery delivery, IMilvaLogger logger, Guid correlationId, bool requeue = false)
        => SafeNackAsync(((RabbitMQJobDelivery)delivery).DeliveryTag, logger, correlationId, requeue);

    /// <summary>
    /// Schedules the next attempt of a failed job. RabbitMQ: waits out the backoff, then republishes to the job's queue.
    /// The original message is settled by the caller afterwards.
    /// </summary>
    private protected virtual Task RetryAsync(JobDelivery delivery, ScheduledJob job, Guid correlationId, int newRetryCount, int maxRetries, int delaySeconds, CancellationToken cancellationToken)
        => RetryJobAsync(job, correlationId, newRetryCount, maxRetries, delaySeconds, cancellationToken);

    /// <summary>
    /// Sends a job that will not be retried to the dead letter queue.
    /// </summary>
    private protected virtual Task PublishToDeadLetterAsync(DlqJobMessage message, Guid correlationId, int retryCount, int maxRetries, CancellationToken cancellationToken)
        => PublishToDLQAsync(message, correlationId, retryCount, maxRetries, cancellationToken);

    /// <summary>
    /// Safely parse OccurrenceId from message headers.
    /// </summary>
    internal static Guid ParseCorrelationId(IReadOnlyBasicProperties properties)
    {
        // Try OccurrenceId header first (new naming)
        if (properties.Headers != null && properties.Headers.TryGetValue("OccurrenceId", out var occurrenceIdObj))
        {
            var occurrenceIdStr = occurrenceIdObj switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => null
            };

            if (Guid.TryParse(occurrenceIdStr, out var occurrenceId))
                return occurrenceId;
        }

        // Fallback to CorrelationId header (backward compatibility)
        if (properties.Headers != null && properties.Headers.TryGetValue("CorrelationId", out var correlationIdObj))
        {
            var correlationIdStr = correlationIdObj switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string str => str,
                _ => null
            };

            if (Guid.TryParse(correlationIdStr, out var correlationId))
                return correlationId;
        }

        // Fallback to CorrelationId property (contains OccurrenceId value)
        if (!string.IsNullOrEmpty(properties.CorrelationId) && Guid.TryParse(properties.CorrelationId, out var fallbackId))
            return fallbackId;

        return Guid.Empty;
    }

    /// <summary>
    /// Safely parse retry count from message headers.
    /// </summary>
    internal static int ParseRetryCount(IReadOnlyBasicProperties properties)
    {
        if (properties.Headers == null || !properties.Headers.TryGetValue("x-retry-count", out var retryObj))
            return 0;

        return retryObj switch
        {
            byte[] bytes when bytes.Length >= 4 => BitConverter.ToInt32(bytes, 0),
            int i => i,
            long l => (int)l,
            _ => 0
        };
    }

    /// <summary>
    /// Thread-safe ACK operation. IChannel is NOT thread-safe, so we serialize operations.
    /// ACK must not be cancelled - it's a protocol-level finalizer.
    /// </summary>
    private async Task SafeAckAsync(ulong deliveryTag, IMilvaLogger logger, Guid jobId)
    {
        if (_channel == null || !_channel.IsOpen)
            return;

        // Use short timeout for lock acquisition, but NEVER cancel the ACK itself
        using var lockCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            await _channelLock.WaitAsync(lockCts.Token);
        }
        catch (OperationCanceledException)
        {
            logger?.Warning("Timeout waiting for channel lock for ACK. Job {JobId} may be redelivered.", jobId);
            return;
        }

        try
        {
            if (_channel != null && _channel.IsOpen)
            {
                // NEVER pass cancellationToken here - ACK must complete
                await _channel.BasicAckAsync(deliveryTag, multiple: false, CancellationToken.None);
                logger?.Debug("Job {JobId} acknowledged (ACK)", jobId);
            }
        }
        catch (ObjectDisposedException)
        {
            logger?.Warning("Channel disposed before ACK for job {JobId}, but job completed successfully", jobId);
        }
        catch (Exception ackEx)
        {
            // Must not reach the caller: it would NACK a job that has already finished and send it to the DLQ
            logger?.Warning(ackEx, "Failed to ACK job {JobId}. The message may be redelivered.", jobId);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    /// <summary>
    /// Thread-safe NACK operation. IChannel is NOT thread-safe, so we serialize operations.
    /// NACK must not be cancelled - it's a protocol-level finalizer.
    /// </summary>
    private async Task SafeNackAsync(ulong deliveryTag, IMilvaLogger logger, Guid correlationId, bool requeue = false)
    {
        if (_channel == null || !_channel.IsOpen)
            return;

        // Use short timeout for lock acquisition, but NEVER cancel the NACK itself
        using var lockCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            await _channelLock.WaitAsync(lockCts.Token);
        }
        catch (OperationCanceledException)
        {
            logger?.Warning("Timeout waiting for channel lock for NACK. CorrelationId {CorrelationId} may be redelivered.", correlationId);
            return;
        }

        try
        {
            if (_channel != null && _channel.IsOpen)
            {
                // NEVER pass cancellationToken here - NACK must complete
                await _channel.BasicNackAsync(deliveryTag, multiple: false, requeue: requeue, CancellationToken.None);
                logger?.Debug("Message NACK'd for CorrelationId {CorrelationId} (Requeue: {Requeue})", correlationId, requeue);
            }
        }
        catch (ObjectDisposedException)
        {
            logger?.Warning("Channel disposed before NACK for CorrelationId {CorrelationId}", correlationId);
        }
        catch (Exception nackEx)
        {
            logger?.Error(nackEx, "Failed to NACK message for CorrelationId {CorrelationId}", correlationId);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    /// <summary>
    /// Thread-safe publish operation. IChannel is NOT thread-safe.
    /// For DLQ publishes, we should not cancel - message must be delivered.
    /// </summary>
    private async Task SafePublishAsync(string exchange, string routingKey, BasicProperties properties, byte[] body, bool allowCancellation = false, CancellationToken cancellationToken = default)
    {
        if (_channel == null || !_channel.IsOpen)
            throw new InvalidOperationException("RabbitMQ channel is not open. Cannot publish message.");

        // Use appropriate token based on whether cancellation is allowed
        var tokenToUse = allowCancellation ? cancellationToken : CancellationToken.None;

        // Use short timeout for lock acquisition
        using var lockCts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await _channelLock.WaitAsync(lockCts.Token);

        try
        {
            if (_channel == null || !_channel.IsOpen)
                throw new InvalidOperationException("RabbitMQ channel closed while waiting for lock.");

            await _channel.BasicPublishAsync(exchange: exchange,
                                             routingKey: routingKey,
                                             mandatory: false,
                                             basicProperties: properties,
                                             body: body,
                                             cancellationToken: tokenToUse);
        }
        finally
        {
            _channelLock.Release();
        }
    }

    /// <summary>
    /// Process job and return disposition for message handling.
    /// </summary>
    private async Task<MessageDisposition> ProcessJobAsync(ScheduledJob job,
                                                           Guid correlationId,
                                                           JobDelivery delivery,
                                                           IServiceProvider scopedProvider,
                                                           int retryCount,
                                                           IMilvaLogger logger,
                                                           CancellationToken cancellationToken)
    {
        var jobExecutor = scopedProvider.GetRequiredService<JobExecutor>();
        var jobTracker = scopedProvider.GetRequiredService<WorkerJobTracker>();

        // Record job start in local store (if outbox service available)
        if (_outboxService != null)
        {
            try
            {
                await _outboxService.GetLocalStore().RecordJobStartAsync(correlationId, job.Id, job.JobNameInWorker, _options.InstanceId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger?.Warning(ex, "Failed to record job start in local store");
            }
        }

        _logger?.Debug("[JOB START] Processing job {JobId} (Type: {JobType}, CorrelationId: {CorrelationId}, RetryCount: {RetryCount})", job.Id, job.JobNameInWorker, correlationId, retryCount);

        // Track job start
        jobTracker.IncrementJobCount(_options.InstanceId);
        _logger?.Debug("[JOB START] Current job count: {JobCount}", jobTracker.GetJobCount(_options.InstanceId));

        // Send immediate heartbeat (with debouncing to prevent queue flooding)
        // This ensures Redis has accurate CurrentJobs for load balancing decisions
        await SendImmediateHeartbeatAsync();

        // A cancel request is kept apart from the worker's own shutdown: only a request stops waiting for a body that ignores
        // its token, while a shutdown waits for running jobs.
        using var cancelRequestCts = new CancellationTokenSource();
        using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, cancelRequestCts.Token);
        var jobCancellationToken = jobCts.Token;

        CancellationListenerService.RegisterJob(correlationId, cancelRequestCts);

        try
        {
            // Publish "Running" status
            if (_outboxService != null)
            {
                try
                {
                    await _outboxService.PublishStatusUpdateAsync(correlationId,
                                                                  job.Id,
                                                                  _options.WorkerId,
                                                                  _options.InstanceId,
                                                                  JobOccurrenceStatus.Running,
                                                                  startTime: DateTime.UtcNow,
                                                                  cancellationToken: CancellationToken.None);

                    // Flush logs after Running status
                    var logPublisher = _serviceProvider.GetService<ILogPublisher>();
                    if (logPublisher != null)
                    {
                        try
                        {
                            await logPublisher.FlushAsync(CancellationToken.None);
                            logger?.Debug("Flushed initial logs after Running status (CorrelationId: {CorrelationId})", correlationId);
                        }
                        catch (Exception flushEx)
                        {
                            logger?.Warning(flushEx, "Failed to flush initial logs after Running status (non-critical)");
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger?.Warning(ex, "Failed to publish Running status");
                }
            }

            var jobInstance = ResolveJob(job.JobNameInWorker, scopedProvider);

            if (jobInstance == null)
            {
                logger?.Error("No IJob implementation found for JobType: {JobType}", job.JobNameInWorker);

                if (_outboxService != null)
                {
                    try
                    {
                        await _outboxService.PublishStatusUpdateAsync(correlationId,
                                                                      job.Id,
                                                                      _options.WorkerId,
                                                                      _options.InstanceId,
                                                                      JobOccurrenceStatus.Failed,
                                                                      endTime: DateTime.UtcNow,
                                                                      exception: $"[PERMANENT FAILURE] No IJob implementation registered for type: {job.JobNameInWorker}",
                                                                      cancellationToken: CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        logger?.Warning(ex, "Failed to publish Failed status");
                    }
                }

                // Sent as a DLQ message rather than NACK-ed: a dead-lettered raw job body would be read without its exception
                await PublishToDeadLetterAsync(new DlqJobMessage
                {
                    Id = job.Id,
                    JobNameInWorker = job.JobNameInWorker,
                    DisplayName = job.DisplayName,
                    JobData = job.JobData,
                    ExecuteAt = job.ExecuteAt,
                    Exception = $"[PERMANENT FAILURE] No IJob implementation registered for type: {job.JobNameInWorker}",
                    Status = JobOccurrenceStatus.Failed
                }, correlationId, retryCount, 0, cancellationToken);

                await AckAsync(delivery, logger, job.Id);

                return MessageDisposition.AlreadyHandled;
            }

            // Execute the job
            var result = await jobExecutor.ExecuteAsync(jobInstance,
                                                        job,
                                                        correlationId,
                                                        _outboxService,
                                                        _options,
                                                        _jobConfigs.GetValueOrDefault(job.JobNameInWorker),
                                                        jobCancellationToken,
                                                        cancelRequestCts.Token);

            // Suspended: the API sends the message again to resume it, so it goes back with the suspension.
            if (result.Status == JobOccurrenceStatus.Suspended && result.Durable != null)
                result.Durable.Job = DurableJobBody(delivery.Body);

            // A job interrupted by this worker stopping has not been cancelled by anyone. Reporting and finalizing it as
            // Cancelled would make a redelivery to this worker skip it, so it goes back to the queue and is re-executed.
            if (result.Status == JobOccurrenceStatus.Cancelled && cancellationToken.IsCancellationRequested)
            {
                logger?.Warning("Job {JobId} (CorrelationId: {CorrelationId}) was interrupted by worker shutdown. Returning it to the queue.", job.Id, correlationId);

                return MessageDisposition.Requeue;
            }

            // The job asked to be run again at a given time: no local retry and no DLQ. The status carries the time;
            // the server reruns workflow steps then, and a standalone job's occurrence simply ends as Failed.
            if (result.Status == JobOccurrenceStatus.Failed && result.RetryAfter.HasValue)
            {
                logger?.Debug("Job {JobId} asked to be retried at {RetryAfter}. Reporting it without a local retry.", job.Id, result.RetryAfter);

                if (_outboxService != null)
                {
                    try
                    {
                        var retryAfterLog = new OccurrenceLog
                        {
                            Timestamp = DateTime.UtcNow,
                            Level = "Warning",
                            Message = $"⏰ Job asked to be retried at {result.RetryAfter.Value:O}. Milvaion reruns workflow steps at that time; a standalone job ends here as Failed.",
                            Data = new Dictionary<string, object>
                            {
                                ["RetryAfter"] = result.RetryAfter.Value
                            },
                            Category = "Retry"
                        };

                        await _outboxService.PublishLogAsync(correlationId, _options.InstanceId, retryAfterLog, CancellationToken.None);
                    }
                    catch { /* Ignore log failure */ }
                }

                await PublishFinalStatusAndFinalizeAsync(correlationId, job.Id, result, logger);

                return MessageDisposition.Ack;
            }

            // Retry logic: If failed and under max retries, republish with incremented retry count
            // Skip retry for permanent failures (e.g., invalid data, business rule violations)
            if (result.Status == JobOccurrenceStatus.Failed && !string.IsNullOrEmpty(result.Exception) && !result.IsPermanentFailure)
            {
                var maxRetries = 3;
                var baseDelaySeconds = 5;

                if (_jobConfigs.TryGetValue(job.JobNameInWorker, out var retryConfig))
                {
                    maxRetries = retryConfig.MaxRetries;
                    baseDelaySeconds = retryConfig.BaseRetryDelaySeconds;
                }

                if (job.MaxWorkerRetries is int limit)
                    maxRetries = Math.Min(maxRetries, limit);

                if (retryCount < maxRetries)
                {
                    // Retry: Republish to main queue with incremented retry count
                    var delaySeconds = (int)Math.Pow(2, retryCount) * baseDelaySeconds;

                    logger?.Debug("Job {JobId} failed (attempt {Attempt}/{MaxRetries}). Retrying in {Delay}s. Exception: {Exception}", job.Id, retryCount + 1, maxRetries, delaySeconds, result.Exception);

                    // Publish retry info to logs
                    if (_outboxService != null)
                    {
                        try
                        {
                            var retryLog = new OccurrenceLog
                            {
                                Timestamp = DateTime.UtcNow,
                                Level = "Warning",
                                Message = $"⚠️ Job failed (attempt {retryCount + 1}/{maxRetries}). Retrying in {delaySeconds}s...",
                                Data = new Dictionary<string, object>
                                {
                                    ["RetryAttempt"] = retryCount + 1,
                                    ["MaxRetries"] = maxRetries,
                                    ["DelaySeconds"] = delaySeconds,
                                    ["NextRetryTime"] = DateTime.UtcNow.AddSeconds(delaySeconds)
                                },
                                Category = "Retry"
                            };

                            await _outboxService.PublishLogAsync(correlationId, _options.InstanceId, retryLog, CancellationToken.None);

                            // Flush retry logs immediately
                            var logPublisher = _serviceProvider.GetService<ILogPublisher>();
                            if (logPublisher != null)
                            {
                                try
                                {
                                    await logPublisher.FlushAsync(CancellationToken.None);
                                    logger?.Debug("Flushed retry logs (CorrelationId: {CorrelationId})", correlationId);
                                }
                                catch (Exception flushEx)
                                {
                                    logger?.Warning(flushEx, "Failed to flush retry logs (non-critical)");
                                }
                            }
                        }
                        catch { /* Ignore log failure */ }
                    }

                    await RetryAsync(delivery, job, correlationId, retryCount + 1, maxRetries, delaySeconds, cancellationToken);

                    // ACK original message NOW (retry message published)
                    await AckAsync(delivery, logger, job.Id);

                    return MessageDisposition.AlreadyHandled;
                }
                else
                {
                    // Max retries exceeded → DLQ
                    logger?.Debug("Job {JobId} failed after {MaxRetries} retries. Moving to DLQ.", job.Id, maxRetries);

                    if (_outboxService != null)
                    {
                        try
                        {
                            var dlqLog = new OccurrenceLog
                            {
                                Timestamp = DateTime.UtcNow,
                                Level = "Error",
                                Message = $"❌ Job failed after {maxRetries} retries. Moving to Dead Letter Queue (DLQ).",
                                Data = new Dictionary<string, object>
                                {
                                    ["TotalRetries"] = maxRetries,
                                    ["FinalStatus"] = "MovedToDLQ"
                                },
                                Category = "Retry"
                            };

                            await _outboxService.PublishLogAsync(correlationId, _options.InstanceId, dlqLog, CancellationToken.None);
                        }
                        catch { /* Ignore log failure */ }

                        result = result with
                        {
                            Status = JobOccurrenceStatus.Failed,
                            EndTime = DateTime.UtcNow,
                            DurationMs = (long)(DateTime.UtcNow - result.StartTime).TotalMilliseconds,
                            Result = null,
                            Exception = $"Max retries ({maxRetries}) exceeded. Original exception: {result.Exception}"
                        };

                        await PublishFinalStatusAndFinalizeAsync(correlationId, job.Id, result, logger);
                    }

                    // Publish to DLQ
                    await PublishToDeadLetterAsync(new DlqJobMessage
                    {
                        Id = job.Id,
                        JobNameInWorker = job.JobNameInWorker,
                        DisplayName = job.DisplayName,
                        JobData = job.JobData,
                        ExecuteAt = job.ExecuteAt,
                        Exception = result.Exception,
                        Status = result.Status
                    }, correlationId, maxRetries, maxRetries, cancellationToken);

                    // ACK original message NOW (DLQ message published)
                    await AckAsync(delivery, logger, job.Id);

                    return MessageDisposition.AlreadyHandled;
                }
            }
            // Handle permanent failures - skip retry and go directly to DLQ
            else if (result.Status == JobOccurrenceStatus.Failed && result.IsPermanentFailure)
            {
                logger?.Debug("Job {JobId} failed with permanent error. Skipping retry, moving to DLQ. Exception: {Exception}", job.Id, result.Exception);

                if (_outboxService != null)
                {
                    try
                    {
                        var dlqLog = new OccurrenceLog
                        {
                            Timestamp = DateTime.UtcNow,
                            Level = "Error",
                            Message = "❌ Permanent failure - job will not be retried. Moving to Dead Letter Queue (DLQ).",
                            Data = new Dictionary<string, object>
                            {
                                ["FailureType"] = "Permanent",
                                ["FinalStatus"] = "MovedToDLQ"
                            },
                            Category = "Retry"
                        };

                        await _outboxService.PublishLogAsync(correlationId, _options.InstanceId, dlqLog, CancellationToken.None);
                    }
                    catch { /* Ignore log failure */ }

                    // The workflow engine recognises a permanent failure by the prefix and does not retry the step.
                    await PublishFinalStatusAndFinalizeAsync(correlationId, job.Id, result with { Exception = $"[PERMANENT FAILURE] {result.Exception}" }, logger);
                }

                // Publish to DLQ
                await PublishToDeadLetterAsync(new DlqJobMessage
                {
                    Id = job.Id,
                    JobNameInWorker = job.JobNameInWorker,
                    DisplayName = job.DisplayName,
                    JobData = job.JobData,
                    ExecuteAt = job.ExecuteAt,
                    Exception = $"[PERMANENT FAILURE] {result.Exception}",
                    Status = result.Status
                }, correlationId, retryCount, 0, cancellationToken); // maxRetries=0 indicates permanent failure

                // ACK original message NOW (DLQ message published)
                await AckAsync(delivery, logger, job.Id);

                return MessageDisposition.AlreadyHandled;
            }

            // Publish final status for successful/cancelled/timeout jobs
            await PublishFinalStatusAndFinalizeAsync(correlationId, job.Id, result, logger);

            return MessageDisposition.Ack;
        }
        finally
        {
            CancellationListenerService.UnregisterJob(correlationId);

            _logger?.Debug("[JOB END] Decrementing job count for InstanceId: {InstanceId}", _options.InstanceId);
            jobTracker.DecrementJobCount(_options.InstanceId);
            _logger?.Debug("[JOB END] Current job count: {JobCount}", jobTracker.GetJobCount(_options.InstanceId));

            await SendImmediateHeartbeatAsync();
        }
    }

    /// <summary>
    /// Sends an immediate heartbeat to update Redis with current job count.
    /// Uses debouncing to prevent flooding RabbitMQ when many jobs complete simultaneously.
    /// </summary>
    private async Task SendImmediateHeartbeatAsync()
    {
        // Debounce: skip if last heartbeat was sent within 1 second
        // This prevents queue flooding when multiple jobs complete simultaneously
        lock (_heartbeatDebouncelock)
        {
            var now = DateTime.UtcNow;

            if ((now - _lastImmediateHeartbeat).TotalMilliseconds < 1000)
            {
                _logger?.Debug("Skipping immediate heartbeat (debounced, last sent {Ms}ms ago)", (now - _lastImmediateHeartbeat).TotalMilliseconds);
                return;
            }

            _lastImmediateHeartbeat = now;
        }

        try
        {
            var workerPublisher = _serviceProvider.GetServices<IHostedService>().OfType<WorkerListenerPublisher>().FirstOrDefault();

            if (workerPublisher != null)
                await workerPublisher.SendAllHeartbeatsAsync(CancellationToken.None);
        }
        catch (ObjectDisposedException)
        {
            // Channel disposed during shutdown - ignore
        }
        catch (Exception ex)
        {
            _logger?.Debug(ex, "Failed to send immediate heartbeat (non-critical)");
        }
    }

    private static IJobBase ResolveJob(string jobType, IServiceProvider serviceProvider)
    {
        // Exact name is the normal case and builds only the job that will run
        if (serviceProvider is IKeyedServiceProvider keyedProvider && keyedProvider.GetKeyedService(typeof(IJobBase), jobType) is IJobBase keyedJob)
            return keyedJob;

        var jobs = serviceProvider.GetServices<IJobBase>();

        return jobs.FirstOrDefault(j => j.GetType().Name.Equals(jobType, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Retries a failed job by republishing it to the main queue with incremented retry count and delay.
    /// </summary>
    private async Task RetryJobAsync(ScheduledJob job,
                                     Guid correlationId,
                                     int newRetryCount,
                                     int maxRetries,
                                     int delaySeconds,
                                     CancellationToken cancellationToken)
    {
        try
        {
            var queueSuffix = _options.RabbitMQ.RoutingKeyPattern.Replace("*", "wildcard").Replace("#", "all");
            var queueName = $"{WorkerConstant.Queues.Jobs}.{queueSuffix}";

            var json = JsonSerializer.Serialize(job);
            var body = Encoding.UTF8.GetBytes(json);

            var properties = new BasicProperties
            {
                Persistent = true,
                CorrelationId = correlationId.ToString(),
                Headers = new Dictionary<string, object>
                {
                    { "CorrelationId", Encoding.UTF8.GetBytes(correlationId.ToString()) },
                    { "x-retry-count", newRetryCount },
                    { "MaxRetries", maxRetries }
                }
            };

            // Delay before republishing (exponential backoff). The original message stays unacked meanwhile,
            // so a worker restart during the delay redelivers it instead of losing the retry.
            await DelayRetryAsync(job.Id, correlationId, delaySeconds, cancellationToken);

            await SafePublishAsync(exchange: "",
                                   routingKey: queueName,
                                   properties: properties,
                                   body: body,
                                   cancellationToken: cancellationToken);

            _logger?.Debug("Job {JobId} republished for retry {RetryCount} after {Delay}s", job.Id, newRetryCount, delaySeconds);
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Failed to republish job {JobId} for retry", job.Id);
            throw;
        }
    }

    /// <summary>
    /// Waits out a retry backoff, keeping the job heartbeat going so the occurrence is not taken for a zombie.
    /// </summary>
    private async Task DelayRetryAsync(Guid jobId, Guid correlationId, int delaySeconds, CancellationToken cancellationToken)
    {
        var heartbeatInterval = _outboxService != null ? _options.Heartbeat?.JobHeartbeatIntervalSeconds ?? 60 : 0;
        var remaining = delaySeconds;

        while (remaining > 0)
        {
            var step = heartbeatInterval > 0 ? Math.Min(remaining, heartbeatInterval) : remaining;

            await Task.Delay(TimeSpan.FromSeconds(step), cancellationToken);

            remaining -= step;

            if (remaining > 0 && heartbeatInterval > 0)
                await _outboxService.PublishJobHeartbeatAsync(correlationId, jobId, _options.WorkerId, _options.InstanceId, CancellationToken.None);
        }
    }

    /// <summary>
    /// Publishes a failed job directly to DLQ with retry count headers.
    /// </summary>
    private async Task PublishToDLQAsync(DlqJobMessage message,
                                         Guid correlationId,
                                         int retryCount,
                                         int maxRetries,
                                         CancellationToken cancellationToken)
    {
        try
        {
            var json = JsonSerializer.Serialize(message);
            var body = Encoding.UTF8.GetBytes(json);

            var properties = new BasicProperties
            {
                Persistent = true,
                CorrelationId = correlationId.ToString(),
                Headers = new Dictionary<string, object>
                {
                    { "CorrelationId", Encoding.UTF8.GetBytes(correlationId.ToString()) },
                    { "x-retry-count", retryCount },
                    { "MaxRetries", maxRetries }
                }
            };

            await SafePublishAsync(exchange: WorkerConstant.DeadLetterExchangeName,
                                   routingKey: WorkerConstant.DeadLetterRoutingKey,
                                   properties: properties,
                                   body: body,
                                   cancellationToken: cancellationToken);

            _logger?.Debug("Job {JobId} published to DLQ with retry count {RetryCount}/{MaxRetries}", message.Id, retryCount, maxRetries);
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Failed to publish job {JobId} to DLQ", message.Id);
            throw;
        }
    }

    /// <summary>
    /// Publishes final job status and finalizes in local store.
    /// </summary>
    /// <summary>
    /// The job message as received, without its durable state: the API puts the current one in when it resumes the occurrence.
    /// </summary>
    internal static System.Text.Json.Nodes.JsonNode DurableJobBody(ReadOnlyMemory<byte> body)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(body.Span) is not System.Text.Json.Nodes.JsonObject job)
                return null;

            foreach (var key in job.Select(p => p.Key).Where(k => string.Equals(k, "durable", StringComparison.OrdinalIgnoreCase)).ToList())
                job.Remove(key);

            return job;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task PublishFinalStatusAndFinalizeAsync(Guid correlationId, Guid jobId, JobExecutionResult result, IMilvaLogger logger)
    {
        if (_outboxService != null)
        {
            try
            {
                // Flush all buffered logs before publishing final status
                var logPublisher = _serviceProvider.GetService<ILogPublisher>();
                if (logPublisher != null)
                {
                    try
                    {
                        await logPublisher.FlushAsync(CancellationToken.None);
                        logger?.Debug("Flushed pending logs for job completion (CorrelationId: {CorrelationId})", correlationId);
                    }
                    catch (Exception flushEx)
                    {
                        logger?.Warning(flushEx, "Failed to flush logs before job completion (non-critical)");
                    }
                }

                using (DurableStatus.With(result.Durable))
                {
                    await _outboxService.PublishStatusUpdateAsync(correlationId,
                                                                  jobId,
                                                                  _options.WorkerId,
                                                                  _options.InstanceId,
                                                                  result.Status,
                                                                  result.StartTime,
                                                                  result.EndTime,
                                                                  result.DurationMs,
                                                                  result.Result,
                                                                  result.Exception,
                                                                  result.RetryAfter,
                                                                  CancellationToken.None);
                }

                // A suspended run is not finished: its resume comes with the same occurrence and attempt.
                if (result.Status == JobOccurrenceStatus.Suspended)
                    await _outboxService.GetLocalStore().ForgetJobAsync(correlationId, CancellationToken.None);
                else
                    await _outboxService.GetLocalStore().FinalizeJobAsync(correlationId, result.Status, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger?.Warning(ex, "Failed to publish final status or finalize job");
            }
        }
    }
}
