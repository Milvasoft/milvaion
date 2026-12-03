using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Services.Messaging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Dispatches jobs to the queue of their worker.
/// </summary>
/// <remarks>
/// The queue lives in the application database, so a message holds the job data with its <c>{{secret:name}}</c> references
/// and the name of its AI connection. They are resolved here only to reject a missing secret, a disabled connection or a
/// used up budget early, and again by <see cref="ResolveAsync"/> when the message is handed to a worker.
/// </remarks>
public sealed class PostgresJobPublisher(PostgresMessageQueue queue, ILoggerFactory loggerFactory, ISecretResolver secretResolver = null, IAiJobConnectionExpander connectionExpander = null, IConnectorJobExpander connectorExpander = null) : IJobPublisher
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresJobPublisher>();

    private readonly JobMessageBodyBuilder _bodyBuilder = new();

    private readonly JobMessageBodyBuilder _resolver = new(secretResolver, connectionExpander: connectionExpander, connectorExpander: connectorExpander);

    /// <inheritdoc/>
    public async Task<bool> PublishJobAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        // Outside the try below on purpose: a missing secret is not a transport problem and must reach the caller.
        await _resolver.ResolveJobDataAsync(job, occurrenceId, cancellationToken);

        var body = await _bodyBuilder.BuildAsync(job, occurrenceId, cancellationToken);

        try
        {
            var workerId = KafkaTopicNames.ResolveWorkerId(job.WorkerId, job.RoutingPattern);

            if (workerId == null)
            {
                _logger.Warning("Job {JobId} ({JobType}) has neither a worker id nor a routing pattern to derive one from. It cannot be dispatched.", job.Id, job.JobNameInWorker);

                return false;
            }

            var occurrence = occurrenceId.ToString();
            var headers = new Dictionary<string, string>
            {
                [KafkaHeaderNames.OccurrenceId] = occurrence,
                [KafkaHeaderNames.CorrelationId] = occurrence,
                [KafkaHeaderNames.JobType] = job.JobNameInWorker ?? string.Empty,
                [KafkaHeaderNames.WorkerId] = workerId,
                [KafkaHeaderNames.ExecuteAt] = job.ExecuteAt.ToString("O", CultureInfo.InvariantCulture)
            };

            var priority = Math.Clamp(job.Priority, ScheduledJob.MinPriority, ScheduledJob.MaxPriority);

            if (await queue.PublishAsync(PostgresMessageQueue.JobQueue(job.ProjectId, workerId), body, headers, job.Id.ToString(), occurrence, priority, cancellationToken))
                return true;

            _logger.Warning("Job {JobId} ({JobType}) could not be routed: worker '{WorkerId}' has no queue. It may never have connected.", job.Id, job.JobNameInWorker, workerId);

            return false;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to publish job {JobId} with OccurrenceId {OccurrenceId} to PostgreSQL", job.Id, occurrenceId);

            return false;
        }
    }

    /// <inheritdoc/>
    public async Task<int> PublishBatchAsync(Dictionary<ScheduledJob, Guid> jobsWithOccurrence, CancellationToken cancellationToken = default)
    {
        var publishedCount = 0;

        foreach (var (job, occurrenceId) in jobsWithOccurrence ?? [])
        {
            try
            {
                if (await PublishJobAsync(job, occurrenceId, cancellationToken))
                    publishedCount++;
            }
            catch (SecretResolutionException ex)
            {
                _logger.Warning("Job {JobId} was not published: {Reason}", job.Id, ex.Message);
            }
        }

        return publishedCount;
    }

    /// <inheritdoc/>
    public async Task<uint> GetQueueMessageCountAsync(string routingPattern, CancellationToken cancellationToken = default)
    {
        try
        {
            var workerId = KafkaTopicNames.ResolveWorkerId(null, routingPattern);

            if (workerId == null)
                return 0;

            // Every project has its own queue for the worker.
            var suffix = $".{workerId.ToLowerInvariant()}";
            var depths = await queue.GetDepthsAsync(null, cancellationToken);
            var ready = depths.Where(d => d.Queue.StartsWith(WorkerConstant.Queues.Jobs, StringComparison.Ordinal) && d.Queue.EndsWith(suffix, StringComparison.Ordinal)).Sum(d => d.Ready);

            return (uint)Math.Min(ready, uint.MaxValue);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to read the queue depth for routing pattern {RoutingPattern}", routingPattern);

            return 0;
        }
    }

    /// <summary>
    /// Job message body with its AI connection and secret references resolved, for the component that hands the message to a worker.
    /// </summary>
    /// <exception cref="SecretResolutionException">A referenced secret could not be resolved, the AI connection is disabled or an AI budget is used up.</exception>
    public static async Task<byte[]> ResolveAsync(byte[] body, Guid occurrenceId, int projectId, JobMessageBodyBuilder resolver, CancellationToken cancellationToken)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        var job = new ScheduledJob { JobNameInWorker = (string)node["jobNameInWorker"], JobData = (string)node["jobData"], MaxWorkerRetries = (int?)node["maxWorkerRetries"], ProjectId = projectId };

        if (await resolver.ResolveJobDataAsync(job, occurrenceId, cancellationToken) is not { } jobData)
            return body;

        node["jobData"] = jobData;

        return JsonSerializer.SerializeToUtf8Bytes(node, JobMessageBodyBuilder.JsonOptions);
    }
}
