using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;
using System.Collections.Concurrent;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// A message leased from the queue table.
/// </summary>
public sealed record PostgresMessage(long Id, Guid LeaseId, string Queue, byte[] Body, Dictionary<string, object> Headers, string MessageId, string CorrelationId, int DeliveryCount);

/// <summary>
/// Depth of one queue.
/// </summary>
public sealed record PostgresQueueDepth(string Queue, long Ready, long Leased);

/// <summary>
/// Queue operations on the <c>TransportMessages</c> table. A claimed message is leased: until the lease expires only its
/// holder can settle it, and an unsettled message becomes visible again afterwards.
/// </summary>
public class PostgresMessageQueue(NpgsqlDataSource dataSource, IOptions<PostgresTransportOptions> options)
{
    /// <summary>
    /// Notification channel. The payload is the queue name.
    /// </summary>
    public const string ChannelName = "milvaion_transport";

    /// <summary>
    /// Suffix of the queues that keep dead-lettered messages for inspection. Nothing consumes them.
    /// </summary>
    public const string DeadSuffix = ".dead";

    // Job messages go to the failed occurrence handler, like on RabbitMQ; everything else is parked next to its queue.
    private const string _deadLetterSetSql = $"""
        "Queue" = CASE WHEN starts_with("Queue", '{WorkerConstant.Queues.Jobs}') THEN '{WorkerConstant.Queues.FailedOccurrences}' ELSE "Queue" || '{DeadSuffix}' END,
        "LeaseId" = NULL, "VisibleAt" = clock_timestamp(), "DeliveryCount" = 0, "DeadLetteredAt" = clock_timestamp(),
        "Headers" = "Headers" || jsonb_build_object('x-death-queue', "Queue", 'x-dlq-reason', @reason::text)
        """;

    private readonly PostgresTransportOptions _options = options.Value;

    /// <summary>
    /// Consumers running in this process, per queue.
    /// </summary>
    public ConcurrentDictionary<string, int> LocalConsumers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Lease duration.
    /// </summary>
    public TimeSpan Lease => TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds));

    /// <summary>
    /// Queue that holds the jobs of a worker.
    /// </summary>
    public static string JobQueue(string workerId) => $"{WorkerConstant.Queues.Jobs}.{workerId.ToLowerInvariant()}";

    /// <summary>
    /// Makes queues known. Publishing to an unknown queue is refused.
    /// </summary>
    public Task DeclareAsync(IEnumerable<string> queues, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync("""
            INSERT INTO "TransportQueues" ("Name") SELECT DISTINCT q FROM unnest(@queues) AS q ORDER BY q ON CONFLICT DO NOTHING
            """, cancellationToken, ("queues", queues.ToArray()));

    /// <summary>
    /// Stores a message and notifies the consumers.
    /// </summary>
    /// <returns>False if the queue was never declared.</returns>
    public async Task<bool> PublishAsync(string queue, byte[] body, IReadOnlyDictionary<string, string> headers, string messageId, string correlationId, int priority, CancellationToken cancellationToken)
        => await dataSource.ScalarAsync<string>("""
            WITH inserted AS (
                INSERT INTO "TransportMessages" ("Queue", "Body", "Headers", "MessageId", "CorrelationId", "Priority")
                SELECT "Name", @body, @headers::jsonb, @messageId::text, @correlationId::text, @priority FROM "TransportQueues" WHERE "Name" = @queue
                RETURNING "Queue")
            SELECT pg_notify(@channel, "Queue")::text FROM inserted
            """, cancellationToken, ("queue", queue), ("body", body), ("headers", JsonSerializer.Serialize(headers)), ("messageId", messageId),
            ("correlationId", correlationId), ("priority", (short)priority), ("channel", ChannelName)) != null;

    /// <summary>
    /// Leases up to <paramref name="limit"/> messages, highest priority first. Concurrent callers never get the same message.
    /// </summary>
    public async Task<List<PostgresMessage>> ClaimAsync(string queue, int limit, CancellationToken cancellationToken)
    {
        var leaseId = Guid.CreateVersion7();

        var claimed = await dataSource.QueryAsync("""
            WITH next AS (
                SELECT "Id" FROM "TransportMessages"
                WHERE "Queue" = @queue AND "VisibleAt" <= clock_timestamp() AND "DeliveryCount" < @max
                ORDER BY "Priority" DESC, "Id" LIMIT @limit
                FOR UPDATE SKIP LOCKED)
            UPDATE "TransportMessages" m SET "LeaseId" = @lease, "VisibleAt" = clock_timestamp() + @duration, "DeliveryCount" = m."DeliveryCount" + 1
            FROM next WHERE m."Id" = next."Id"
            RETURNING m."Id", m."Body", m."Headers"::text, m."MessageId", m."CorrelationId", m."DeliveryCount", m."Priority"
            """, r => (Priority: r.GetInt16(6), Message: new PostgresMessage(r.GetInt64(0), leaseId, queue, r.GetFieldValue<byte[]>(1), ReadHeaders(r.GetString(2)),
                                                                             r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5))),
            cancellationToken, ("queue", queue), ("max", _options.MaxDeliveries), ("limit", limit), ("lease", leaseId), ("duration", Lease));

        // UPDATE ... RETURNING does not keep the order.
        return [.. claimed.OrderByDescending(c => c.Priority).ThenBy(c => c.Message.Id).Select(c => c.Message)];
    }

    /// <summary>
    /// Deletes a handled message.
    /// </summary>
    /// <returns>False if the lease was lost: the message has been or will be delivered again.</returns>
    public async Task<bool> AckAsync(PostgresMessage message, CancellationToken cancellationToken)
        => await dataSource.ExecuteAsync("""DELETE FROM "TransportMessages" WHERE "Id" = @id AND "LeaseId" = @lease""", cancellationToken, ("id", message.Id), ("lease", message.LeaseId)) == 1;

    /// <summary>
    /// Gives messages back, to be delivered after <paramref name="delay"/>. The delivery does not count.
    /// </summary>
    public Task<int> RequeueAsync(IReadOnlyCollection<PostgresMessage> messages, TimeSpan delay, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync("""
            UPDATE "TransportMessages" m SET "LeaseId" = NULL, "VisibleAt" = clock_timestamp() + @delay, "DeliveryCount" = GREATEST(0, m."DeliveryCount" - 1)
            FROM unnest(@ids, @leases) AS held(id, lease) WHERE m."Id" = held.id AND m."LeaseId" = held.lease
            """, cancellationToken, ("ids", messages.Select(m => m.Id).ToArray()), ("leases", messages.Select(m => m.LeaseId).ToArray()), ("delay", delay));

    /// <summary>
    /// Dead-letters a leased message.
    /// </summary>
    public async Task<bool> DeadLetterAsync(PostgresMessage message, string reason, CancellationToken cancellationToken)
        => await dataSource.ExecuteAsync($"""UPDATE "TransportMessages" SET {_deadLetterSetSql} WHERE "Id" = @id AND "LeaseId" = @lease""", cancellationToken,
                                         ("id", message.Id), ("lease", message.LeaseId), ("reason", reason)) == 1;

    /// <summary>
    /// Extends the leases of messages still being handled.
    /// </summary>
    /// <returns>How many leases were still held.</returns>
    public Task<int> RenewAsync(IReadOnlyCollection<PostgresMessage> messages, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync("""
            UPDATE "TransportMessages" m SET "VisibleAt" = clock_timestamp() + @duration
            FROM unnest(@ids, @leases) AS held(id, lease) WHERE m."Id" = held.id AND m."LeaseId" = held.lease
            """, cancellationToken, ("ids", messages.Select(m => m.Id).ToArray()), ("leases", messages.Select(m => m.LeaseId).ToArray()), ("duration", Lease));

    /// <summary>
    /// Dead-letters messages whose consumers kept disappearing, and deletes old entries of the <c>.dead</c> queues.
    /// </summary>
    /// <returns>Number of messages dead-lettered.</returns>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var deadLettered = await dataSource.ExecuteAsync($"""
            UPDATE "TransportMessages" SET {_deadLetterSetSql} WHERE "Id" IN (
                SELECT "Id" FROM "TransportMessages"
                WHERE "DeliveryCount" >= @max AND "VisibleAt" <= clock_timestamp() AND right("Queue", {DeadSuffix.Length}) <> '{DeadSuffix}'
                FOR UPDATE SKIP LOCKED)
            """, cancellationToken, ("max", _options.MaxDeliveries), ("reason", "MaxDeliveries"));

        await dataSource.ExecuteAsync($"""
            DELETE FROM "TransportMessages" WHERE right("Queue", {DeadSuffix.Length}) = '{DeadSuffix}' AND "DeadLetteredAt" < clock_timestamp() - @retention
            """, cancellationToken, ("retention", TimeSpan.FromDays(Math.Max(1, _options.DeadLetterRetentionDays))));

        return deadLettered;
    }

    /// <summary>
    /// Messages waiting and leased, for one queue or (null) for every known queue.
    /// </summary>
    public Task<List<PostgresQueueDepth>> GetDepthsAsync(string queue, CancellationToken cancellationToken)
        => dataSource.QueryAsync("""
            SELECT q."Name",
                   COUNT(m."Id") FILTER (WHERE m."LeaseId" IS NULL OR m."VisibleAt" <= clock_timestamp()),
                   COUNT(m."Id") FILTER (WHERE m."LeaseId" IS NOT NULL AND m."VisibleAt" > clock_timestamp())
            FROM (SELECT "Name" FROM "TransportQueues" UNION SELECT "Queue" FROM "TransportMessages") q
            LEFT JOIN "TransportMessages" m ON m."Queue" = q."Name"
            WHERE @queue::text IS NULL OR q."Name" = @queue::text
            GROUP BY q."Name" ORDER BY q."Name"
            """, r => new PostgresQueueDepth(r.GetString(0), r.GetInt64(1), r.GetInt64(2)), cancellationToken, ("queue", queue));

    private static Dictionary<string, object> ReadHeaders(string json)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json).ToDictionary(h => h.Key, h => (object)h.Value.ToString(), StringComparer.Ordinal);
}
