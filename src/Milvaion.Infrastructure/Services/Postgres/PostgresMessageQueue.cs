using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;
using System.Globalization;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// A message leased from the queue table.
/// </summary>
public sealed record PostgresMessage(long Id, Guid LeaseId, string Queue, byte[] Body, Dictionary<string, object> Headers, string MessageId, string CorrelationId, int DeliveryCount);

/// <summary>
/// Depth of one queue.
/// </summary>
public sealed record PostgresQueueDepth(string Queue, long Ready, long Leased, long Consumers = 0);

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

    // Heartbeat row of a running consumer; its value is the queue name.
    private const string _consumerPrefix = "transport:consumer:";

    // Row of an instance whose lease of an occurrence another instance took over: "transport:fenced:{occurrence}:{instance}".
    private const string _fencedPrefix = "transport:fenced:";

    // How long a fenced instance stays fenced. Long enough for status updates that a worker kept through an outage.
    private static readonly TimeSpan _fencedFor = TimeSpan.FromDays(7);

    private readonly PostgresTransportOptions _options = options.Value;
    private readonly PostgresKeyValueStore _entries = new(dataSource);

    /// <summary>
    /// Lease duration.
    /// </summary>
    public TimeSpan Lease => TimeSpan.FromSeconds(Math.Max(1, _options.LeaseSeconds));

    /// <summary>
    /// Records that a consumer is running, for one lease. Every API instance counts it.
    /// </summary>
    public Task ReportConsumerAsync(Guid consumerId, string queue, CancellationToken cancellationToken)
        => _entries.SetAsync($"{_consumerPrefix}{consumerId}", queue, Lease, cancellationToken);

    /// <summary>
    /// Removes the record of a stopped consumer.
    /// </summary>
    public Task RemoveConsumerAsync(Guid consumerId, CancellationToken cancellationToken)
        => _entries.DeleteAsync($"{_consumerPrefix}{consumerId}", cancellationToken);

    /// <summary>
    /// Queue that holds one project's jobs of a worker. Projects never share a queue, so a worker cannot receive another project's jobs.
    /// </summary>
    public static string JobQueue(int projectId, string workerId) => $"{WorkerConstant.Queues.Jobs}.{projectId.ToString(CultureInfo.InvariantCulture)}.{workerId.ToLowerInvariant()}";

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
    /// Stores several messages without headers in one statement and notifies the consumers once.
    /// </summary>
    /// <returns>How many were stored: 0 if the queue was never declared.</returns>
    public async Task<int> PublishManyAsync(string queue, byte[][] bodies, CancellationToken cancellationToken)
        => bodies.Length == 0 ? 0 : await dataSource.ScalarAsync<int>("""
            WITH inserted AS (
                INSERT INTO "TransportMessages" ("Queue", "Body", "Headers", "Priority")
                SELECT q."Name", b.body, '{}'::jsonb, 0
                FROM "TransportQueues" q, unnest(@bodies::bytea[]) WITH ORDINALITY AS b(body, position)
                WHERE q."Name" = @queue
                ORDER BY b.position
                RETURNING 1),
            counted AS (SELECT count(*)::int AS n FROM inserted)
            SELECT n, CASE WHEN n > 0 THEN pg_notify(@channel, @queue) END FROM counted
            """, cancellationToken, ("queue", queue), ("bodies", bodies), ("channel", ChannelName));

    /// <summary>
    /// Leases up to <paramref name="limit"/> messages, highest priority first. Concurrent callers never get the same message.
    /// </summary>
    /// <param name="queue">Queue name.</param>
    /// <param name="limit">Most messages to lease.</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="excludedJobTypes">Values of the <c>JobType</c> header to leave in the queue.</param>
    /// <param name="holder">
    /// Worker instance that takes the leases, or null. When a message whose lease expired unsettled under another holder is
    /// taken, that holder is fenced for the message's occurrence: see <see cref="GetFencedAsync"/>.
    /// </param>
    public async Task<List<PostgresMessage>> ClaimAsync(string queue, int limit, CancellationToken cancellationToken, IReadOnlyCollection<string> excludedJobTypes = null, string holder = null)
    {
        var leaseId = Guid.CreateVersion7();

        // "LeaseId" is still set on a visible message only when its lease expired without a settle: its holder may still run it.
        var claimed = await dataSource.QueryAsync($"""
            WITH next AS (
                SELECT "Id", "LeaseId" AS "PreviousLease", "LeasedBy" AS "PreviousHolder" FROM "TransportMessages"
                WHERE "Queue" = @queue AND "VisibleAt" <= clock_timestamp() AND "DeliveryCount" < @max
                  AND COALESCE("Headers" ->> 'JobType', '') <> ALL(@excluded)
                ORDER BY "Priority" DESC, "Id" LIMIT @limit
                FOR UPDATE SKIP LOCKED),
            claimed AS (
                UPDATE "TransportMessages" m SET "LeaseId" = @lease, "LeasedBy" = @holder::text, "VisibleAt" = clock_timestamp() + @duration, "DeliveryCount" = m."DeliveryCount" + 1
                FROM next WHERE m."Id" = next."Id"
                RETURNING m."Id", m."Body", m."Headers", m."MessageId", m."CorrelationId", m."DeliveryCount", m."Priority", next."PreviousLease", next."PreviousHolder"),
            fenced AS (
                INSERT INTO "CoordinationEntries" ("Key", "Value", "ExpiresAt")
                SELECT DISTINCT '{_fencedPrefix}' || lower(c."CorrelationId") || ':' || c."PreviousHolder", c."PreviousHolder", clock_timestamp() + @fencedFor
                FROM claimed c
                WHERE @holder::text IS NOT NULL AND c."PreviousLease" IS NOT NULL AND c."PreviousHolder" IS NOT NULL AND c."PreviousHolder" <> @holder::text
                  AND c."CorrelationId" IS NOT NULL
                ON CONFLICT ("Key") DO UPDATE SET "ExpiresAt" = EXCLUDED."ExpiresAt")
            SELECT "Id", "Body", "Headers"::text, "MessageId", "CorrelationId", "DeliveryCount", "Priority" FROM claimed
            """, r => (Priority: r.GetInt16(6), Message: new PostgresMessage(r.GetInt64(0), leaseId, queue, r.GetFieldValue<byte[]>(1), ReadHeaders(r.GetString(2)),
                                                                             r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4), r.GetInt32(5))),
            cancellationToken, ("queue", queue), ("max", _options.MaxDeliveries), ("limit", limit), ("lease", leaseId), ("duration", Lease),
            ("excluded", excludedJobTypes?.ToArray() ?? []), ("holder", string.IsNullOrWhiteSpace(holder) ? null : holder), ("fencedFor", _fencedFor));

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
    /// Schedules the next attempt of a leased message: new headers, visible after <paramref name="delay"/>, and a fresh delivery count.
    /// </summary>
    public async Task<bool> RetryAsync(PostgresMessage message, IReadOnlyDictionary<string, string> headers, TimeSpan delay, CancellationToken cancellationToken)
        => await dataSource.ExecuteAsync("""
            UPDATE "TransportMessages" SET "LeaseId" = NULL, "VisibleAt" = clock_timestamp() + @delay, "DeliveryCount" = 0, "Headers" = "Headers" || @headers::jsonb
            WHERE "Id" = @id AND "LeaseId" = @lease
            """, cancellationToken, ("id", message.Id), ("lease", message.LeaseId), ("delay", delay), ("headers", JsonSerializer.Serialize(headers))) == 1;

    /// <summary>
    /// Dead-letters a leased message with the failure added to its JSON body and headers.
    /// </summary>
    public async Task<bool> DeadLetterAsync(PostgresMessage message, string exception, int status, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken)
        => await dataSource.ExecuteAsync($"""
            UPDATE "TransportMessages" SET {_deadLetterSetSql} || @headers::jsonb,
                "Body" = convert_to((convert_from("Body", 'UTF8')::jsonb || jsonb_build_object('exception', @exception::text, 'status', @status::integer))::text, 'UTF8')
            WHERE "Id" = @id AND "LeaseId" = @lease
            """, cancellationToken, ("id", message.Id), ("lease", message.LeaseId), ("reason", "Failed"), ("headers", JsonSerializer.Serialize(headers)),
            ("exception", exception), ("status", status)) == 1;

    /// <summary>
    /// Reads a leased message of a queue, or null when the lease is not held (any more).
    /// </summary>
    public async Task<PostgresMessage> GetLeasedAsync(string queue, long id, Guid leaseId, CancellationToken cancellationToken)
        => (await dataSource.QueryAsync("""
            SELECT "Body", "Headers"::text, "MessageId", "CorrelationId", "DeliveryCount" FROM "TransportMessages"
            WHERE "Id" = @id AND "LeaseId" = @lease AND "Queue" = @queue
            """, r => new PostgresMessage(id, leaseId, queue, r.GetFieldValue<byte[]>(0), ReadHeaders(r.GetString(1)), r.IsDBNull(2) ? null : r.GetString(2),
                                          r.IsDBNull(3) ? null : r.GetString(3), r.GetInt32(4)),
            cancellationToken, ("id", id), ("lease", leaseId), ("queue", queue))).FirstOrDefault();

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
        => RenewAsync([.. messages.Select(m => (m.Id, m.LeaseId))], null, cancellationToken);

    /// <summary>
    /// Extends leases, optionally only those of one queue.
    /// </summary>
    /// <returns>How many leases were still held.</returns>
    public Task<int> RenewAsync((long Id, Guid LeaseId)[] leases, string queue, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync("""
            UPDATE "TransportMessages" m SET "VisibleAt" = clock_timestamp() + @duration
            FROM unnest(@ids, @leases) AS held(id, lease) WHERE m."Id" = held.id AND m."LeaseId" = held.lease AND (@queue::text IS NULL OR m."Queue" = @queue::text)
            """, cancellationToken, ("ids", leases.Select(l => l.Id).ToArray()), ("leases", leases.Select(l => l.LeaseId).ToArray()), ("queue", queue), ("duration", Lease));

    /// <summary>
    /// Extends leases of one queue and returns those still held.
    /// </summary>
    public Task<List<(long Id, Guid LeaseId)>> RenewHeldAsync((long Id, Guid LeaseId)[] leases, string queue, CancellationToken cancellationToken)
        => dataSource.QueryAsync("""
            UPDATE "TransportMessages" m SET "VisibleAt" = clock_timestamp() + @duration
            FROM unnest(@ids, @leases) AS held(id, lease) WHERE m."Id" = held.id AND m."LeaseId" = held.lease AND m."Queue" = @queue
            RETURNING m."Id", m."LeaseId"
            """, r => (r.GetInt64(0), r.GetGuid(1)), cancellationToken, ("ids", leases.Select(l => l.Id).ToArray()), ("leases", leases.Select(l => l.LeaseId).ToArray()),
            ("queue", queue), ("duration", Lease));

    /// <summary>
    /// Occurrences of a queue for which the given instances may no longer report: the job message is leased by another
    /// instance, or another instance took the message over after the instance's lease expired unsettled.
    /// </summary>
    /// <param name="queue">Job queue of the worker.</param>
    /// <param name="reports">Occurrence id and reporting instance id pairs.</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>The fenced pairs, occurrence ids lower case.</returns>
    public async Task<HashSet<(string OccurrenceId, string InstanceId)>> GetFencedAsync(string queue, IReadOnlyCollection<(Guid OccurrenceId, string InstanceId)> reports, CancellationToken cancellationToken)
    {
        if (reports.Count == 0)
            return [];

        var fenced = await dataSource.QueryAsync($"""
            SELECT r.occurrence, r.instance FROM unnest(@occurrences, @instances) AS r(occurrence, instance)
            LEFT JOIN LATERAL (
                SELECT m."LeasedBy" FROM "TransportMessages" m
                WHERE m."Queue" = @queue AND lower(m."CorrelationId") = r.occurrence AND m."LeaseId" IS NOT NULL AND m."LeasedBy" IS NOT NULL
                LIMIT 1) held ON true
            WHERE CASE WHEN held."LeasedBy" IS NOT NULL THEN held."LeasedBy" <> r.instance
                       ELSE EXISTS (SELECT 1 FROM "CoordinationEntries" e
                                    WHERE e."Key" = '{_fencedPrefix}' || r.occurrence || ':' || r.instance AND e."ExpiresAt" > clock_timestamp()) END
            """, r => (r.GetString(0), r.GetString(1)), cancellationToken, ("queue", queue),
            ("occurrences", reports.Select(r => r.OccurrenceId.ToString()).ToArray()), ("instances", reports.Select(r => r.InstanceId).ToArray()));

        return [.. fenced];
    }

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

        // Records of crashed consumers. The coordination cleanup only runs when PostgreSQL is the coordination store.
        await dataSource.ExecuteAsync("""DELETE FROM "CoordinationEntries" WHERE starts_with("Key", @prefix) AND "ExpiresAt" <= clock_timestamp()""", cancellationToken, ("prefix", _consumerPrefix));
        await dataSource.ExecuteAsync("""DELETE FROM "CoordinationEntries" WHERE starts_with("Key", @prefix) AND "ExpiresAt" <= clock_timestamp()""", cancellationToken, ("prefix", _fencedPrefix));

        return deadLettered;
    }

    /// <summary>
    /// Messages waiting and leased, for one queue or (null) for every known queue.
    /// </summary>
    public Task<List<PostgresQueueDepth>> GetDepthsAsync(string queue, CancellationToken cancellationToken)
        => dataSource.QueryAsync("""
            SELECT q."Name",
                   COUNT(m."Id") FILTER (WHERE m."LeaseId" IS NULL OR m."VisibleAt" <= clock_timestamp()),
                   COUNT(m."Id") FILTER (WHERE m."LeaseId" IS NOT NULL AND m."VisibleAt" > clock_timestamp()),
                   (SELECT COUNT(*) FROM "CoordinationEntries" e WHERE starts_with(e."Key", @prefix) AND e."Value" = q."Name" AND e."ExpiresAt" > clock_timestamp())
            FROM (SELECT "Name" FROM "TransportQueues" UNION SELECT "Queue" FROM "TransportMessages") q
            LEFT JOIN "TransportMessages" m ON m."Queue" = q."Name"
            WHERE @queue::text IS NULL OR q."Name" = @queue::text
            GROUP BY q."Name" ORDER BY q."Name"
            """, r => new PostgresQueueDepth(r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3)), cancellationToken, ("queue", queue), ("prefix", _consumerPrefix));

    private static Dictionary<string, object> ReadHeaders(string json)
        => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json).ToDictionary(h => h.Key, h => (object)h.Value.ToString(), StringComparer.Ordinal);
}
