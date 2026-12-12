---
id: reliability
title: Reliability
sidebar_position: 8
description: Retries, DLQ, failure handling, and system resilience.
---


# Reliability Patterns

This guide covers Milvaion's built-in reliability mechanisms including retry policies, dead letter queues, zombie detection, and idempotency patterns.

## Overview

Milvaion implements multiple reliability patterns:

| Pattern | Purpose | How It Works |
|---------|---------|--------------|
| **Publisher Confirms** | Never lose a message on the way in | Broker acknowledges each publish |
| **Retry with Backoff** | Recover from transient failures | Exponential delay between attempts |
| **Dead Letter Queue** | Isolate permanently failed jobs | RabbitMQ DLX routing |
| **Zombie Detection** | Recover stuck jobs | Background service monitoring |
| **Distributed Locking** | Prevent duplicate dispatch | Redis locks |
| **Idempotency** | Safe re-execution | CorrelationId tracking |
| **Auto-Disable** | Circuit breaker for failing jobs | Consecutive failure threshold |
| **Graceful Shutdown** | No data loss on stop | CancellationToken propagation |

---

## Publisher Confirms

### What They Guarantee

At-least-once delivery has two halves. Manual acknowledgement protects the **consuming** side:
a worker that dies mid-job never acks, so RabbitMQ redelivers the message. Publisher confirms
protect the **publishing** side.

Without them, a publish completes as soon as the bytes leave the socket. If the broker rejects
the message, runs out of disk, or drops the connection before writing it, the publisher has
already moved on and nothing is reported — the job simply never runs, and no error is logged
anywhere.

Every channel Milvaion publishes on is opened with confirms and confirm tracking enabled, so
the publish call only completes once RabbitMQ has acknowledged the message, and throws on a
nack or a timeout.

| Channel | Publishes |
|---------|-----------|
| API job dispatcher | Job messages to workers |
| Worker job consumer | Retry and dead-letter republishes |
| Worker status publisher | Execution status updates |
| Worker log publisher | Streamed execution logs |
| Worker listener publisher | Registration and heartbeat |

### What This Means For You

A publish that returns without throwing is safely with the broker. A publish that throws did
**not** reach it and is worth retrying — treat the exception as a real failure rather than a
transient warning.

The cost is latency: each publish now waits for a round trip to the broker. That is deliberate.
Consume-only channels are left without confirms, since the guarantee is meaningless there and
the overhead is not.

> Confirms say the **broker** accepted the message, not that a worker executed it. Delivery to
> a worker is covered by manual ack and redelivery; execution outcome is covered by retries,
> the dead letter queue and zombie detection, all described below.

---

## Retry with Exponential Backoff

### How It Works

When a job throws an exception:

```
1. Worker catches exception
2. Worker NACKs the message (no requeue)
3. Worker waits based on exponential backoff
4. Worker republishes to main queue with retry count
5. Worker consumes and retries
6. After max retries → Dead Letter Queue
```

### Configuration

```json
{
  "JobConsumers": {
    "SendEmailJob": {
      "MaxRetries": 5,
      "BaseRetryDelaySeconds": 10
    }
  }
}
```

### Backoff Schedule

### Exponential Backoff Formula

The retry delay is calculated using the following formula:

```
Delay = BaseRetryDelaySeconds × 2^(attempt - 1)
```

**Example** (`BaseRetryDelaySeconds = 10`):

```
Attempt 1: 0s   (immediate)
Attempt 2: 10s
Attempt 3: 20s
Attempt 4: 40s
Attempt 5: 80s
Attempt 6: DLQ ~2.5 min total

```

> The first attempt is executed immediately and does not apply a delay.
> Exponential backoff starts from the second attempt.

> Attempt numbering starts at 1.
> The delay formula is applied only for attempts ≥ 2.

### Retry Headers

Each retry includes metadata in RabbitMQ headers:

```
x-retry-count: 3
MaxRetries: 5
CorrelationId: abc-123
```

---

## Dead Letter Queue (DLQ)

### What Is It?

Jobs that fail after all retry attempts are moved to a **Dead Letter Queue** for manual review. This prevents:

- Infinite retry loops
- Resource waste on permanent failures
- Log pollution

### DLQ Flow

```
Job fails after MaxRetries
        ↓
Worker publishes to DLQ exchange (dlx_scheduled_jobs, routing key failed_jobs)
        ↓
FailedOccurrenceHandler consumes from DLQ queue
        ↓
Creates FailedOccurrence record in PostgreSQL
        ↓
Occurrence status updated to Failed
        ↓
Visible in Dashboard → Failed Executions
```

### Viewing Failed Jobs

**Dashboard**: Navigate to **Failed Executions**

**API**:
```bash
curl -X PATCH http://localhost:5000/api/v1/jobs/occurrences/failed \
  -H "X-ApiKey: $MILVAION_API_KEY" -H "Content-Type: application/json" -d '{}'
```

### Resolving Failed Jobs

Mark as resolved with notes:

```bash
curl -X PUT http://localhost:5000/api/v1/jobs/occurrences/occurrence/failed \
  -H "X-ApiKey: $MILVAION_API_KEY" -H "Content-Type: application/json" \
  -d '{
    "idList": ["FAILED_OCCURRENCE_ID"],
    "resolved": { "value": true, "isUpdated": true },
    "resolutionNote": { "value": "Fixed data and requeued manually", "isUpdated": true },
    "resolutionAction": { "value": "Manually resolved", "isUpdated": true }
  }'
```

### Jira Issues

A failed execution can have a Jira issue. Switch it on per project under **Settings → Integrations → Jira**. Switched off, nothing goes to Jira and the fields are kept for later. When it is on:

| Setting | Meaning |
|---------|---------|
| Jira connection | A [Jira connection](39-connectors.md) of the project. Calls go from the API with its token. |
| Jira project key, issue type, labels | Where the issue is opened (`OPS`, `Bug`). |
| Open an issue for every failure by itself | Without it, only the **Open in Jira** button on a failure opens one. |
| Transition that closes an issue | When every failure on an issue is resolved, the issue makes this transition. Empty: only a comment. **Find** lists the transitions of an issue you name. |
| Webhook secret | A project secret. Jira closing the issue then resolves the failures. |

- A failure of a job that already has an open issue does not open a second one: the open issue gets a comment, and the failure shares it.
- Resolving failures in Milvaion (the page, the API or MCP) comments on their issue with who resolved them and the note, and closes it when no unresolved failure is left on it.
- Opening needs `FailedOccurrenceManagement.Update`; saving the setting needs `ConnectorManagement.Update`, since it chooses whose token goes to Jira.
- A Jira error is kept on the failure; the button then offers to try again. The list shows each failure's issue key next to its name.

To let Jira resolve failures, create a webhook in Jira (**System → WebHooks**) for *Issue updated*, with the address the dialog shows (`/api/v1/issuetracker/jira/<project-slug>/hook`) and the value of the webhook secret as its secret. When an issue reaches a status of the *Done* category, the failures on it are resolved by `Jira` with the note `Closed in Jira as OPS-12.` A wrong signature or an unknown project answers `401`.

### Manual Retry

Re-trigger a failed job:

```bash
curl -X POST http://localhost:5000/api/v1/jobs/job/trigger \
  -H "Content-Type: application/json" \
  -d '{"jobId": "YOUR_JOB_ID", "reason": "Manual retry after fix"}'
```

---

## Zombie Detection

### What Is a Zombie Job?

A **zombie job** is an occurrence stuck in `Running` or `Queued` status because:

- Worker crashed mid-execution
- Network partition during processing
- Worker ran out of memory
- Process was killed unexpectedly
- Scheduler or worker can't access RabbitMQ

### How Detection Works

The `ZombieOccurrenceDetector` background service:

1. Runs every 5 minutes (configurable)
2. Queries for occurrences stuck beyond threshold
3. Marks them as `Failed` with reason "Zombie detected"
4. Optionally requeues for retry

### Configuration

```json
{
  "MilvaionConfig": {
    "ZombieOccurrenceDetector": {
      "Enabled": true,
      "CheckIntervalSeconds": 300,
      "ZombieTimeoutMinutes": 10
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable zombie detection |
| `CheckIntervalSeconds` | `300` | Interval (in seconds) between zombie detection checks. |
| `ZombieTimeoutMinutes` | `10` | Time before considered zombie |

### Per-Job Timeout

Jobs can override the global threshold:

```json
{
  "JobConsumers": {
    "LongRunningJob": {
      "ExecutionTimeoutSeconds": 7200
    }
  }
}
```

This job won't be marked as zombie for 2 hours.

---

## Distributed Locking

### Why Locking?

When running multiple API instances, you need to prevent:

- Same job dispatched twice
- Race conditions during cron trigger
- Duplicate occurrences created

### Redis Lock Implementation

```
1. Dispatcher polls Redis for due jobs
2. For each job, attempt to acquire lock:
   SET Milvaion:JobScheduler:lock:{jobId} {instanceId} NX EX 600
3. If lock acquired → dispatch job
4. If lock exists → skip (another instance handling)
5. Release lock after dispatch
```

### Lock TTL

Default: **10 minutes** (600 seconds)

This ensures that even if the dispatcher crashes, the lock will expire and another instance can take over.

---

## Idempotency

### The Problem

Due to at-least-once delivery, a job might execute multiple times if:

- Worker crashes after completing but before ACK
- Network partition during ACK
- Message redelivered after timeout

### The Solution: CorrelationId

Every occurrence has a unique `CorrelationId`. Workers track completed jobs:

```csharp
// Worker checks local store before executing
if (await _localStore.IsJobFinalizedAsync(correlationId))
{
    // Already completed - ACK and skip
    await SafeAckAsync(deliveryTag);
    return;
}

// Execute job
await ExecuteJobAsync(job);

// Mark as finalized
await _localStore.FinalizeJobAsync(correlationId, status);
```

### Making Your Jobs Idempotent

Design jobs to be safe for re-execution:

```csharp
public async Task ExecuteAsync(IJobContext context)
{
    var data = JsonSerializer.Deserialize<OrderJobData>(context.Job.JobData);
    
    // Check if already processed using business key
    var existingOrder = await _db.Orders.FirstOrDefaultAsync(o => o.ExternalId == data.OrderId);
    
    if (existingOrder != null)
    {
        context.LogInformation($"Order {data.OrderId} already processed, skipping");
        return;
    }
    
    // Process order
    await ProcessOrderAsync(data);
}
```

---

## Auto-Disable (Circuit Breaker)

### What Is It?

If a job fails repeatedly (e.g., due to misconfiguration), auto-disable prevents:

- Wasted compute resources
- Log spam
- Alert fatigue

### How It Works

```
Job fails → Increment consecutiveFailureCount
        ↓
Check: consecutiveFailureCount >= threshold?
        ↓
Yes → Set job.isActive = false
        ↓
Log warning, send notification
```

### Configuration

**Global (API):**
```json
{
  "MilvaionConfig": {
    "JobAutoDisable": {
      "Enabled": true,
      "ConsecutiveFailureThreshold": 5,
      "FailureWindowMinutes": 60
    }
  }
}
```

**Per-Job (via Dashboard or API):**
```json
{
  "autoDisableSettings": {
    "enabled": true,
    "threshold": 10
  }
}
```

### Re-enabling a Job

1. **Dashboard**: Go to job detail → Click "Re-enable"
2. **API**: Update `isActive` to `true`

```bash
curl -X PUT http://localhost:5000/api/v1/jobs/job \
  -H "Content-Type: application/json" \
  -d '{
    "id": "YOUR_JOB_ID",
    "isActive": { "value": true, "isUpdated": true }
  }'
```

---

## Graceful Shutdown

### Worker Shutdown Flow

When a worker receives SIGTERM:

```
1. Stop accepting new messages (cancel consumer)
2. Set CancellationToken for running jobs
3. Wait for running jobs to complete (with timeout)
4. ACK all completed jobs
5. Exit cleanly
```

### Implementation

```csharp
// In your job - check cancellation
public async Task ExecuteAsync(IJobContext context)
{
    foreach (var item in items)
    {
        // Check before each unit of work
        context.CancellationToken.ThrowIfCancellationRequested();
        
        await ProcessItemAsync(item, context.CancellationToken);
    }
}
```

### Shutdown Timeout

Workers wait up to 30 seconds for jobs to complete. Configure in Kubernetes:

```yaml
spec:
  terminationGracePeriodSeconds: 60
```

---

## Offline Resilience

### What Is It?

Workers can continue processing when network connectivity is lost:

1. **Status updates** queued in local SQLite
2. **Logs** stored locally
3. **Periodic sync** attempts when online
4. **Automatic replay** on reconnection

### Configuration

```json
{
  "Worker": {  
    "OfflineResilience": {
      "Enabled": true,
      "LocalStoragePath": "./worker_data",
      "SyncIntervalSeconds": 30,
      "MaxSyncRetries": 3,
      "CleanupIntervalHours": 1,
      "RecordRetentionDays": 1
    }
  }
}
```

### Flow

```
RabbitMQ unavailable?
        ↓
Yes → Store status/logs in SQLite
        ↓
Background sync service checks every 30s
        ↓
RabbitMQ available ? Replay queued messages
        ↓
Clear synced records after RecordRetentionDays (1 by default)
```

---

## Schedule Recovery on Restart

### What Is It?

The live schedule — when each job runs next — lives in a Redis sorted set that the
dispatcher polls. When the API starts, it reconciles that set with the jobs in the
database, so a deploy, a crash or a Redis flush does not lose the schedule.

### The Rule: Redis Is Authoritative

Recovery **fills gaps only**. It never overwrites a run time Redis already holds.

| Situation | What recovery does |
|-----------|--------------------|
| Redis has a run time for the job | Leaves it alone |
| Redis is empty, job is recurring | Derives the next run from the cron expression |
| Redis is empty, job is one-time and never ran | Schedules it at `executeAt` |
| Redis is empty, job is one-time and `completedAt` is set | Skips it — it is finished |
| Cron expression cannot be parsed | Skips it, rather than scheduling in the past |

The reason for the first row is the important one. The `executeAt` column is the
*configured start time*, not the next run — see
**[Core Concepts](03-core-concepts.md)**. For a recurring job that has been running for
a while it sits in the past. Writing it back into the sorted set would put every such job
at a due time, and the next dispatcher poll would fire the entire catalogue at once.

:::note Upgrading
If you are coming from a version where a deploy caused all recurring jobs to run at
once, this is the change that fixes it. No migration or manual cleanup is needed —
recovery simply stops overwriting the live schedule.
:::

### Verifying After a Deploy

Open **Upcoming Executions** in the dashboard, or:

```bash
curl -H "X-ApiKey: $MILVAION_API_KEY" \
  "https://milvaion.example.com/api/v1/jobs/upcoming?withinHours=24"
```

Every recurring job should show a future run time. The screen also flags jobs that are
active and recurring but hold no run time at all — those will never fire, and nothing
else in the product surfaces that.

### Startup Log

```
Repopulating Redis with active jobs from database...
Startup recovery (Redis) completed. ZSET: 3 added, 128 already scheduled. Cache: 131 warmed. Total active jobs: 131.
```

On a normal restart with Redis still up, expect **`already scheduled` to account for
almost everything** and `added` to be near zero. A large `added` count means Redis lost
its data and the schedule was rebuilt from cron expressions.

---

## Best Practices

### 1. Set Appropriate Timeouts

```json
{
  "JobConsumers": {
    "QuickApiCall": { "ExecutionTimeoutSeconds": 30 },
    "EmailCampaign": { "ExecutionTimeoutSeconds": 300 },
    "DataMigration": { "ExecutionTimeoutSeconds": 86400 }
  }
}
```

### 2. Distinguish Transient vs Permanent Errors

```csharp
try
{
    await _api.CallAsync();
}
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.ServiceUnavailable)
{
    // Transient - will retry
    throw;
}
catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.BadRequest)
{
    // Permanent - log and fail immediately
    context.LogError("Invalid request, will not retry");
    throw;
}
```

### 3. Use Idempotency Keys

```csharp
// Use business key for deduplication
var idempotencyKey = $"order-{data.OrderId}";
if (await _cache.ExistsAsync(idempotencyKey))
{
    context.LogInformation("Already processed");
    return;
}

await ProcessAsync(data);
await _cache.SetAsync(idempotencyKey, "1", TimeSpan.FromDays(7));
```

### 4. Monitor DLQ Size

Alert when DLQ grows:

```sql
SELECT COUNT(*) FROM "FailedOccurrences" 
WHERE "Resolved" = false 
AND "FailedAt" > NOW() - INTERVAL '24 hours';
```

---

## Failure Testing

The guarantees on this page are checked by a failure-injection ("chaos") suite in `tests/Milvaion.ChaosTests`. It
starts a real installation, breaks it while jobs run, and checks the outcome against two independent records: what
Milvaion stored in its database, and a ledger that the job code itself writes on every start and every finish of its
body. A job counts as **lost** when its body never finished; as **duplicated** when its body finished twice, or two
attempts of it ran at the same time.

### How the Suite Works

- PostgreSQL, Redis and RabbitMQ run in Testcontainers on fixed host ports, so they can be stopped, frozen and started
  again without the API or the workers losing track of them.
- The API runs as one or more real processes (`dotnet Milvaion.Api.dll`), and the workers as processes of a small worker
  built with the .NET SDK (`tests/Milvaion.ChaosTests.Worker`). A kill is a hard kill (`SIGKILL` on Linux,
  `TerminateProcess` on Windows): no shutdown hooks run, nothing is acknowledged or flushed.
- Jobs are created and triggered through the REST API, the way a user does it.
- Every wait is a poll with a deadline. Fixed delays appear only as the length of an outage.
- Each scenario runs in both topologies where it applies: **Redis + RabbitMQ**, and **PostgreSQL only** with workers on
  the [worker gateway](37-worker-gateway.md).

### Scenarios and Guarantees

| Scenario | Topologies | What is injected | What is guaranteed |
|----------|------------|------------------|--------------------|
| Worker killed mid-job | both | Worker process killed while a job runs; another instance of the worker starts | The job is delivered again (RabbitMQ requeues the unacknowledged message; the gateway hands it out again when its lease expires) and runs once more, never in two places at once. The occurrence ends `Completed`, the second attempt is recorded as a redelivery, and the logs of the killed attempt are kept |
| Worker killed and not replaced | both | Worker killed, no worker for a while | The zombie detector marks the occurrence `Unknown` once its heartbeat is older than its `ZombieTimeoutMinutes`, with the reason in the exception. A worker that comes back later still finishes the job, once |
| API killed | both | API killed while jobs are queued, running and about to fall due; restarted after the due time | Every due job gets exactly one occurrence, including those that fell due while the API was down. Status updates and logs sent during the downtime are not lost; every body finishes once |
| Several API instances | both | Three API instances poll the same due jobs | Each due job is dispatched once (a per-job lock plus a re-read of the schedule under the lock). A recurring job fires each slot once |
| PostgreSQL restarted | both | Database stopped and started while jobs run and fall due | The API stays up and reconnects. Status updates and logs written during the outage reach the database; nothing is dispatched twice |
| PostgreSQL frozen | both | Database paused, so connections hang instead of failing | Same as a restart |
| RabbitMQ restarted | Redis + RabbitMQ | Broker restarted with jobs running and waiting in its queues | Queues and messages are durable. Workers and the API reconnect by themselves; every job runs to the end once |
| Redis restarted | Redis + RabbitMQ | Redis restarted (with its append-only file, as in the shipped compose files) | The schedule and dispatching recover; recurring jobs go on firing, due one-time jobs run once |
| Redis loses its data | Redis + RabbitMQ | `FLUSHALL` while jobs wait in the schedule | The schedule is rebuilt from the database without an API restart; nothing waiting in it is lost |
| Workflow engine killed between steps | both | API killed while the second of three steps runs | The run resumes at the right step: the finished step is not run again, the running step finishes on its worker and is taken over by the restarted engine, the next step starts after it |
| Job runs past its timeout | both | A job that runs longer than `ExecutionTimeoutSeconds` | The occurrence ends `TimedOut`; a timed out job is not retried |
| Job ignores its cancellation token | both | A body that never looks at its token | The occurrence still ends `TimedOut` when the timeout fires. The body is abandoned and a warning is logged |
| Job always fails | both | A job that throws every time, `MaxRetries` = 2 | Three attempts, then `Failed` and one failed-occurrence record with `RetryCount` 2. The logs of every attempt are kept. Other jobs of the worker keep running meanwhile |
| Poison message | both | An unreadable message put straight into a worker's job queue | It is set aside (dead-lettered), not redelivered for ever; the jobs behind it run |
| Burst of due jobs | both | 2,000 one-time jobs due in the same second, two worker instances | All 2,000 run, each exactly once |
| Gateway worker cut off past its lease | PostgreSQL only | A worker instance frozen while its job runs, for longer than `LeaseSeconds`; a second instance of the worker is up | The second instance takes the job over. When the first is back, its first lease renewal tells it the lease is gone and it cancels its run; its status updates and settle are refused. The occurrence ends `Completed` by the second instance, and only one body finishes |

Retries after a crash are at-least-once: a body that was killed halfway runs again from the beginning. Design job
bodies to be idempotent, as described under [Idempotency](#idempotency).

On the worker gateway, a worker instance that cannot reach the API for longer than `PostgresTransport:LeaseSeconds`
loses the leases of its running jobs. If the same instance gets such a job again, it keeps the running attempt and
takes over the new lease.

If **another** instance gets it, the leases are fenced. Every lease records the instance that holds it, and the lease
id works as a fencing token:

- A renewal answers with the leases that are not held any more. The first instance cancels such a run the way a user
  cancellation does, and nothing settles it.
- A settle with the old lease is refused, as before.
- Status updates of the first instance for that occurrence are refused while another instance holds the job's lease,
  and for seven days after the job has been settled. Updates a worker kept through a long outage cannot overwrite the
  outcome of the instance that took over.

Fencing keeps Milvaion's record of the job right, but it cannot stop the first body while that instance is cut off:
nothing reaches it. Both bodies can run at the same time:

- The overlap starts when the second instance takes the job, at the earliest `LeaseSeconds` after the first
  instance's last successful renewal.
- It ends when the first instance renews again after it is back. While jobs run, a renewal goes out every
  `LeaseSeconds / 3`, and a renewal that is overdue goes out at once (within a quarter of a second). Add the time the
  body takes to stop on its cancellation token. A body that ignores the token is abandoned, not stopped, and runs to its
  end, even though its outcome is refused.
- If the first instance never reaches the API again, its body runs to its end.

So keep `LeaseSeconds` (default 60) well above the API and database outages you expect. Make job bodies idempotent, as
described under [Idempotency](#idempotency). Side effects outside Milvaion, such as writes to your own systems, are not
fenced. Workers whose SDK sends no instance id with its leases (language SDKs before 1.3.1, the .NET SDK 11.4.1 and
earlier) are not fenced.

### What the Suite Found

The first runs of the suite found five faults, each fixed with a test of its own:

| Fault | Fix |
|-------|-----|
| After an outage, a late `Running` update that arrived in the same status batch as the final status replaced it, and the occurrence stayed `Running` for ever although its job had completed | A non-final update never replaces a final one of the same attempt within a batch |
| A job body that ignored its cancellation token was reported `Completed` long after its timeout, instead of `TimedOut` | The timeout ends the wait whatever the body does; the body is abandoned with a warning |
| After Redis lost its data, no job was scheduled again until the API was restarted | The dispatcher keeps a marker in Redis; when it disappears, the schedule is rebuilt from the database |
| After Redis lost its data, RabbitMQ workers were unknown to the API and their jobs were skipped until the workers restarted | A worker registers again when its keys are gone |
| A gateway job whose lease expired during an outage was run a second time, beside the first, by the same worker | The running attempt takes over the new lease |
| A gateway job whose lease another instance took over kept running on the first instance, which could still report its outcome | Leases are fenced: a renewal names the lost leases and the first instance cancels its run; its status updates are refused |

### Running the Suite

The suite needs Docker and the .NET SDK. It builds the API and the chaos worker itself.

```bash
dotnet build tests/Milvaion.ChaosTests -c Release
dotnet test tests/Milvaion.ChaosTests -c Release --no-build --filter "Category=Chaos"
```

One topology, or one scenario:

```bash
dotnet test tests/Milvaion.ChaosTests -c Release --no-build --filter "Category=Chaos&FullyQualifiedName~_PostgresOnly"
dotnet test tests/Milvaion.ChaosTests -c Release --no-build --filter "FullyQualifiedName~WorkerCrash"
```

| Setting | Default | Description |
|---------|---------|-------------|
| `CHAOS_BURST_SIZE` | `2000` | Jobs in the burst scenario |

A full run takes about half an hour per topology. The output of every API and worker process and the ledger are kept
under `bin/<configuration>/net11.0/chaos-runs/` of the test project. The suite is not part of the regular CI run; the
**Chaos - Failure Injection** workflow (`.github/workflows/chaos.yml`) runs it nightly and on demand, one job per
topology, and keeps those logs as an artifact.

To keep the runs short, the suite uses shorter intervals than the defaults: a zombie check every 5 seconds, a gateway
lease of 10 seconds, a workflow engine claim of 15 seconds. The behaviour is the same with the defaults; only the
waiting is longer.

---

## What's Next?

- **[Scaling](09-scaling.md)** - Horizontal scaling strategies
- **[Monitoring](10-monitoring.md)** - Metrics and alerting
- **[Database Maintenance](11-maintenance.md)** - Cleanup and retention
