# Worker Protocol

This document describes how a worker talks to Milvaion, independent of any programming language. The .NET worker SDK (`Milvasoft.Milvaion.Sdk.Worker`) and the Node.js, Go, Python, Java, PHP and Rust worker SDKs under `sdks/` all implement it. A worker written in any other language that follows this document works with an unmodified Milvaion API.

A worker needs two connections:

- **RabbitMQ** for everything that flows between the worker and the API: jobs, status updates, logs, heartbeats and registration.
- **Redis** (optional) only to receive cancellation requests. Without it, jobs cannot be cancelled from the dashboard.

### Transports

RabbitMQ is the default transport and the one this document describes. A deployment can use Apache Kafka instead. The message bodies, outcomes, retry limits and cancellation stay the same; topics, keys, headers, commits and the retry delay topic are described in [KAFKA-TRANSPORT.md](KAFKA-TRANSPORT.md).

| SDK | RabbitMQ | Kafka |
|---|---|---|
| .NET | yes | yes |
| Node.js | yes | yes |
| Go | yes | yes |
| Java | yes | yes |
| Python | yes | yes |
| PHP | yes | yes |
| Rust | yes | yes |
| Ruby | yes | yes |

Every worker SDK supports both. The .NET SDK's Hangfire and Quartz adapters (external schedulers) are RabbitMQ only for now.

## Conventions

- Every message body is UTF-8 JSON.
- The API reads property names **case-insensitively**. The examples use camelCase. The one exception is the `metadata` string inside the registration message, which must use **PascalCase** property names.
- Enums are sent as **numbers**.
- Timestamps are ISO 8601 strings in UTC, for example `2026-11-13T09:00:00.000Z`.
- Ids (`jobId`, `occurrenceId`) are GUID strings.

### Identifiers

| Name | Meaning | Example |
|---|---|---|
| `workerId` | The worker application. Identical on every replica. | `report-worker` |
| `instanceId` | One running process. Generate a new one at every start: `{workerId}-{8 hex chars}`. | `report-worker-4817786d` |
| job name | The name the job is registered and dispatched under (`JobNameInWorker`). Unique within a worker. | `SendEmailJob` |
| `occurrenceId` | One execution of a job. Also called the correlation id. | GUID |

### Enums

`JobOccurrenceStatus`

| Value | Name |
|---|---|
| 0 | Queued |
| 1 | Running |
| 2 | Completed |
| 3 | Failed |
| 4 | Cancelled |
| 5 | TimedOut |
| 6 | Unknown |
| 7 | Skipped |
| 8 | Suspended |

`Suspended` is not a final status. It is reported only by a worker that supports [durable execution](#durable-execution).

## Broker topology

All queues are durable and not exclusive or auto-deleted. Every queue declaration must use the same queue type as the API (`MilvaionConfig:RabbitMQ:QueueType`). For a quorum setup, add the argument `x-queue-type: quorum` to every queue a worker declares. RabbitMQ refuses a redeclaration whose arguments differ from the existing queue.

| Name | Kind | Direction | Purpose |
|---|---|---|---|
| `jobs.topic` | topic exchange, durable | API → worker | Job dispatch |
| `dlx_scheduled_jobs` | direct exchange, durable | worker → API | Dead letter exchange |
| `failed_jobs_queue` | queue, bound to `dlx_scheduled_jobs` with key `failed_jobs` | worker → API | Jobs that exhausted retries or failed permanently |
| `scheduled_jobs_queue.{suffix}` | queue, one per job name | API → worker | Jobs of that type |
| `job_status_updates_queue` | queue | worker → API | Status updates |
| `worker_logs_queue` | queue | worker → API | Occurrence logs |
| `worker_heartbeat_queue` | queue | worker → API | Instance heartbeats |
| `worker_registration_queue` | queue | worker → API | Registration |

Worker → API messages are published to the default exchange (`""`) with the queue name as the routing key. Use publisher confirms so a message the broker did not accept is reported as an error.

### Job queues and routing

Each job name gets its own queue and routing pattern:

1. **Routing pattern.** Use the configured value, or generate one: strip a trailing `Job` (case-insensitive) from the job name, lowercase it, and form `{workerId lowercased}.{name}.*`. For example, `SendEmailJob` in `report-worker` becomes `report-worker.sendemail.*`.
2. **Queue name.** In the pattern, replace `*` with `wildcard` and `#` with `all`, then prefix it with `scheduled_jobs_queue.`. The example above becomes `scheduled_jobs_queue.report-worker.sendemail.wildcard`.
3. **Declare the queue** with these arguments, plus the queue type argument if you use quorum queues:
   - `x-dead-letter-exchange: dlx_scheduled_jobs`
   - `x-dead-letter-routing-key: failed_jobs`
4. **Bind the queue** to `jobs.topic` using the pattern.

The worker sends each pattern to the API at registration. The API stores it on the worker's jobs and publishes them with the routing key `pattern` with `*` replaced by `job`, for example `report-worker.sendemail.job`.

Set the consumer prefetch (QoS) of each job queue to the number of jobs of that type the instance may run in parallel. Consume with manual acknowledgement.

## Registration

Publish to `worker_registration_queue` at startup and again after every reconnect. The API keeps registrations in Redis, so a worker that reconnects without re-registering can disappear from the dashboard.

```json
{
  "workerId": "report-worker",
  "instanceId": "report-worker-4817786d",
  "displayName": "report-worker (report-worker-4817786d)",
  "hostName": "worker-pod-1",
  "ipAddress": "10.0.0.12",
  "routingPatterns": { "SendEmailJob": "report-worker.sendemail.*" },
  "jobDataDefinitions": { "SendEmailJob": "{\"type\":\"object\",\"properties\":{\"to\":{\"type\":\"string\"}}}" },
  "jobResultDefinitions": {},
  "jobTypes": ["SendEmailJob"],
  "maxParallelJobs": 16,
  "version": "1.0.0",
  "metadata": "{\"IsExternal\":false,\"ExternalScheduler\":null,\"ProcessorCount\":8,\"OSVersion\":\"Linux 6.8\",\"RuntimeVersion\":\"Node.js v22.16.0\",\"HeartbeatInterval\":30,\"Sdk\":\"node\",\"SdkVersion\":\"1.0.0\",\"JobConfigs\":[{\"JobType\":\"SendEmailJob\",\"ConsumerId\":\"sendemail-consumer\",\"MaxParallelJobs\":8,\"ExecutionTimeoutSeconds\":600}]}"
}
```

- `jobDataDefinitions` and `jobResultDefinitions` map a job name to a JSON Schema serialized as a string. The dashboard uses the data schema to build the job data form. Both maps are optional.
- `maxParallelJobs` is the capacity of the whole instance.
- `metadata` is a JSON string, not an object, and its property names are PascalCase.
- `Sdk` in `metadata` names the language the worker is built with (`dotnet`, `node`, `go`, `python`, `java`, `php` or `rust`, or your own), and `SdkVersion` its SDK version. The dashboard shows them on the worker.

## Heartbeats

Publish to `worker_heartbeat_queue` every `HeartbeatInterval` seconds (default 30). Also publish one immediately when a job starts or ends, at most one per second, so the API's load balancing sees the current job count.

```json
{
  "workerId": "report-worker",
  "instanceId": "report-worker-4817786d",
  "currentJobs": 3,
  "memoryBytes": 123456789,
  "cpuUsagePercent": 12.5,
  "timestamp": "2026-11-13T09:00:00.000Z",
  "isStopping": false
}
```

- `cpuUsagePercent` is process CPU time over wall-clock time since the previous heartbeat, summed across cores, so one fully busy core is 100.
- On graceful shutdown, send one heartbeat with `currentJobs: 0` and `isStopping: true`. The API then releases the instance's capacity immediately instead of waiting for it to time out.

## Receiving a job

The body of a delivery is the scheduled job:

```json
{
  "id": "0193...",
  "displayName": "Send welcome mail",
  "jobNameInWorker": "SendEmailJob",
  "jobData": "{\"to\":\"user@example.com\"}",
  "executeAt": "2026-11-13T09:00:00Z",
  "cronExpression": "0 9 * * *",
  "workerId": "report-worker",
  "routingPattern": "report-worker.sendemail.*",
  "executionTimeoutSeconds": 600,
  "zombieTimeoutMinutes": null,
  "version": 3
}
```

- Additional properties may be present. Ignore the ones you do not use. Current examples are the scheduling settings `timeZoneId`, `missedRunPolicy`, `maxCatchUpRuns`, `priority` and `exclusionCalendarIds`. They are applied by the API before the message is sent, so a worker has nothing to do with them.
- `jobData` is a JSON string, not an object.

### Priority

Each job message carries the job's priority, 0 (lowest, the default) to 9 (highest), in the AMQP `priority` property. When several jobs are due in the same dispatcher cycle, the API publishes the higher priority ones first.

Job queues are not priority queues yet: they are declared without `x-max-priority`, so the broker delivers in publish order and ignores the property. Do not add `x-max-priority` to your queue declaration on your own. RabbitMQ refuses to redeclare an existing queue with different arguments (`PRECONDITION_FAILED`), and every SDK must declare a queue the same way. If queue priorities are introduced, this document will describe the change and the queue migration it needs.

Read the occurrence id from the first of these that holds a GUID. A header value may arrive as bytes or as a string.

1. The `OccurrenceId` header
2. The `CorrelationId` header
3. The message's `correlation_id` property

Read the retry count from the `x-retry-count` header. If it is missing, the retry count is 0.

The body of a workflow step has an `attempt`: 0 for the first dispatch, one more each time the workflow engine runs the step again. The occurrence id stays the same, so a worker that remembers finished occurrences must remember them by occurrence id and attempt. Put `attempt` into the status updates of the occurrence: the API ignores an update of an earlier attempt. The field is absent for other jobs, and older API versions never send it; an update without it is accepted.

If the body is not valid JSON, reject the message without requeue (`basic.nack`, `requeue=false`). The queue dead-letters it.

## Executing a job

1. If the delivery is marked as redelivered, the previous attempt may have crashed. Publish a `Running` status and a `Warning` log that says so.
2. Increment the instance's job count and send an immediate heartbeat.
3. Publish a `Running` status with `startTime`.
4. Find the handler for `jobNameInWorker` (case-insensitive). If none exists, handle it as a permanent failure with the exception `No IJob implementation registered for type: {name}`.
5. Run the handler with a timeout. Use the first value that is set:
   1. the job's `executionTimeoutSeconds`
   2. the job type's configured timeout
   3. the worker default (3600 s)

   A value of 0 or less means no timeout.
6. While the job runs, publish a `Running` status every `JobHeartbeatIntervalSeconds` (default 60). This refreshes the occurrence's heartbeat so the zombie detector does not mark it `Unknown`.
7. Flush the occurrence's buffered logs.
8. Report the outcome as described in the next section.
9. Decrement the job count and send an immediate heartbeat.

### Outcomes

| Outcome | Status published | Message handling |
|---|---|---|
| Success | `Completed` (2), with `result`, `startTime`, `endTime` and `durationMs` | ack |
| Timeout | `TimedOut` (5), with `exception` | ack |
| Cancelled by request | `Cancelled` (4) | ack |
| Interrupted by the worker shutting down | none | nack with requeue, so the job runs again |
| Failure, retries left | none, the occurrence stays `Running` | republish for retry, then ack |
| Failure, no retries left | `Failed` (3), with `exception` | publish to the DLQ, then ack |
| Permanent failure | `Failed` (3), with `exception` prefixed with `[PERMANENT FAILURE] ` | publish to the DLQ, then ack |
| Suspended by durable code | `Suspended` (8), with `durable` (see [Durable execution](#durable-execution)) | ack; do not retry and do not dead-letter |

`result` is a string. A structured result is serialized to JSON. If the handler returns nothing, send `Job {name} completed successfully`.

### Retries

The default `MaxRetries` is 3 and the default `BaseRetryDelaySeconds` is 5. When the job body has `maxWorkerRetries`, `MaxRetries` is at most that number; it is `0` for a workflow step with a policy, whose retries the workflow engine makes. The field is absent otherwise, and older API versions never send it. A failure with `retryCount < MaxRetries` is retried as follows:

1. Publish a `Warning` log with the category `Retry`, for example `Job failed (attempt 1/3). Retrying in 5s...`.
2. Wait `BaseRetryDelaySeconds * 2^retryCount` seconds. Keep sending job heartbeats during the wait, and do not ack the original message yet. If the worker dies during the wait, the broker redelivers the job.
3. Republish the job body unchanged to the job's own queue on the default exchange, with:
   - `persistent`
   - `correlation_id` set to the occurrence id
   - headers `CorrelationId` (the occurrence id as bytes), `x-retry-count` (`retryCount + 1`) and `MaxRetries`
4. Ack the original message.

### Dead letter queue

Publish to exchange `dlx_scheduled_jobs` with routing key `failed_jobs`, using these properties:

- `persistent`
- `correlation_id` set to the occurrence id
- headers `CorrelationId` (bytes), `x-retry-count` and `MaxRetries`. For a permanent failure, set `MaxRetries` to `0`.

```json
{
  "id": "0193...",
  "displayName": "Send welcome mail",
  "jobNameInWorker": "SendEmailJob",
  "jobData": "{\"to\":\"user@example.com\"}",
  "executeAt": "2026-11-13T09:00:00Z",
  "status": 3,
  "exception": "Max retries (3) exceeded. Original exception: ..."
}
```

Prefix the exception of a permanent failure with `[PERMANENT FAILURE] `, here and in the status update: the workflow engine does not retry a step that failed with it. The API creates a failed occurrence record from this message.

## Status updates

Publish to `job_status_updates_queue` as a persistent message:

```json
{
  "occurrenceId": "0193...",
  "jobId": "0193...",
  "workerId": "report-worker",
  "instanceId": "report-worker-4817786d",
  "status": 2,
  "startTime": "2026-11-13T09:00:00.000Z",
  "endTime": "2026-11-13T09:00:04.200Z",
  "durationMs": 4200,
  "result": "{\"sent\":true}",
  "exception": null,
  "messageTimestamp": "2026-11-13T09:00:04.201Z"
}
```

Flush the occurrence's logs before publishing a final status.

## Durable execution

Durable execution lets job code sleep for hours or wait for an event without holding a worker. The code makes three kinds of durable calls:

| Call (.NET name) | What it does |
|---|---|
| `StepAsync(name, fn)` | Runs `fn` once and records its result. On a later run of the same occurrence it returns the recorded result without running `fn`. |
| `SleepAsync(duration)` | Waits. A sleep of 10 seconds or less waits in the worker. A longer one suspends the occurrence until the time is reached. |
| `WaitForEventAsync(name, timeout, correlation)` | Suspends the occurrence until an event with this name arrives (`POST /workflows/events`) or the timeout passes. It returns whether the event arrived and its payload. |

Each call gets a position: 0 for the first durable call of the run, then 1, 2 and so on. A worker keeps a **checkpoint** for each position. When the occurrence is resumed, the worker runs the job code again from the start, and each durable call finds its checkpoint by position.

A worker that does not support durable execution needs to do nothing. Its updates never carry `resume`, and the API fails a resumed occurrence that such a worker picks up with `[PERMANENT FAILURE] ... does not support durable execution ...`. Every instance of a worker that runs durable jobs should therefore use an SDK that supports it.

### Checkpoints

```json
{ "seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true, "timedOut": false, "createdAt": "2026-12-17T09:00:00Z", "doneAt": "2026-12-17T09:00:01Z" }
```

| Field | Meaning |
|---|---|
| `seq` | The position, from 0. At most 1000 durable calls per occurrence. |
| `kind` | `0` step, `1` sleep, `2` event wait. |
| `name` | The step name or the event name, 1 to 100 characters. A sleep is named `sleep`. |
| `result` | A step's result as a JSON text (for example `"42"` or `"{\"id\":7}"`), at most 262144 characters. For an event, the payload the event carried, as JSON text. Absent for a sleep. |
| `until` | For a sleep, when it ends. For a wait, when it times out. UTC. |
| `correlation` | For a wait, the correlation it accepts. Absent means any correlation. At most 200 characters. |
| `done` | Whether the call finished. |
| `timedOut` | For a wait: it finished without an event. |
| `createdAt`, `doneAt` | When the call started and finished. UTC. |

### Job body

A resumed occurrence is delivered as a new message. The body is the original job body with one more property:

```json
{
  "id": "0193...",
  "jobNameInWorker": "OrderJob",
  "durable": { "version": 1, "resume": 2, "checkpoints": [ { "seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true } ] }
}
```

- `version` is the protocol version, currently `1`. If it is greater than the version the SDK supports, fail the occurrence permanently: `[PERMANENT FAILURE] ... Upgrade the worker SDK.`
- `resume` is the number of this run: absent or `0` for the first run, then 1, 2 and so on.
- The first run of an occurrence has no `durable` property.
- Read property names case-insensitively, as everywhere in the job body.

### Running the code

For each durable call at position `seq`:

1. If a checkpoint for `seq` exists, its `kind` and `name` must match the call. If not, fail permanently with a message that names both, for example `[PERMANENT FAILURE] Durable replay does not match at position 1: the code called step 'ship', but the occurrence recorded step 'reserve' there.` The code between durable calls must take the same path on every run. If a recorded step result cannot be read as the type the code expects, that is the same failure.
2. **Step.** A `done` checkpoint returns its recorded `result`. Without a checkpoint, run the function, serialize its result to JSON, record `{seq, kind: 0, name, result, done: true}`, and report the checkpoint at once (see [Status updates](#status-updates-of-a-durable-run)). A result longer than 262144 characters is a permanent failure.
3. **Sleep.** A `done` checkpoint, or one whose `until` has passed, returns at once. Record it as `done` if it was not. For a checkpoint still running, suspend until its `until`. Without a checkpoint: a sleep of 10 s or less waits in the worker and records a `done` checkpoint. A longer sleep records `{seq, kind: 1, name: "sleep", until, done: false}` and suspends until `until`.
4. **Event wait.** A `done` checkpoint returns the event, or no event if `timedOut`. A checkpoint whose `until` has passed is recorded as `done` with `timedOut: true` and returns no event. A checkpoint that is still open suspends again. Without a checkpoint, record `{seq, kind: 2, name, correlation, until: now + timeout, done: false}` and suspend with `waitSeq = seq`.
5. Suspending stops the job code (in .NET, by throwing an exception the job must not swallow). After the run suspends, every further durable call suspends again, even if the code catches the first one. Durable calls must not run in parallel: refuse a second call while one is in progress.

### Status updates of a durable run

Every status update of an occurrence that a durable-aware worker runs carries `resume`: the `resume` of the body, or `0` for the first run. The API uses it to ignore late updates of an earlier run.

When a step, a sleep or a timed-out wait finishes, report its checkpoint at once with a `Running` status, so a crash afterwards does not repeat it:

```json
{ "occurrenceId": "0193...", "status": 1, "resume": 0, "durable": { "version": 1, "checkpoints": [ { "seq": 0, "kind": 0, "name": "charge", "result": "42", "done": true, "createdAt": "..." } ] } }
```

When the code suspends, publish a `Suspended` status. It carries every checkpoint the run recorded, the time to resume, the position of the wait (for an event wait), and the job body to send again:

```json
{
  "occurrenceId": "0193...",
  "status": 8,
  "resume": 0,
  "durable": {
    "version": 1,
    "checkpoints": [ { "seq": 1, "kind": 2, "name": "order.approved", "correlation": "order-1", "until": "2026-12-18T09:00:00Z", "done": false, "createdAt": "..." } ],
    "suspendUntil": "2026-12-18T09:00:00Z",
    "waitSeq": 1,
    "job": { "id": "0193...", "jobNameInWorker": "OrderJob", "jobData": "{}" }
  }
}
```

- `job` is the body of the delivery as received, without its `durable` property. The API stores it and sends it again with the merged checkpoints.
- After publishing `Suspended`, ack the message. Do not retry it and do not dead-letter it. A worker that remembers finished occurrences must not remember this one as finished: the same occurrence id and attempt come back.
- A suspended run frees its slot: count it like a finished job for heartbeats and concurrency.

### What the API does

- It keeps the first checkpoint reported for each position, and closes an open checkpoint when a later report of the same call is `done`.
- At `suspendUntil` it sends the job body again with `durable` and `resume` raised by one. It marks a wait whose `until` has passed as `done` and `timedOut`.
- An event sent with `POST /workflows/events` closes the open wait of every suspended occurrence of the project with that name and an accepted correlation. Its payload becomes the checkpoint's `result`, and the occurrence is sent at once. An event that arrives while a wait is being reported (up to 10 s before the wait started) is still given to it. A second event for a wait that is already closed is ignored.
- A suspended occurrence can be cancelled. It ends as `Cancelled` and is not sent again.
- A new attempt of a workflow step starts with no checkpoints.

## Logs

Publish occurrence logs to `worker_logs_queue` as persistent messages. Send them in batches, for example every 500 ms or every 50 entries.

```json
{
  "logs": [
    {
      "occurrenceId": "0193...",
      "workerId": "report-worker-4817786d",
      "log": {
        "timestamp": "2026-11-13T09:00:01.000Z",
        "level": "Information",
        "message": "Mail sent",
        "data": { "to": "user@example.com" },
        "category": "UserCode",
        "exceptionType": null
      },
      "messageTimestamp": "2026-11-13T09:00:01.000Z"
    }
  ],
  "batchTimestamp": "2026-11-13T09:00:01.500Z",
  "count": 1
}
```

- `level` is one of `Debug`, `Information`, `Warning` or `Error`.
- `workerId` here is the instance id.
- The API also accepts a single log entry, that is one `logs[]` element, as the whole body.

## Cancellation

Subscribe to the Redis pub/sub channel `{KeyPrefix}cancellation_channel`. The default prefix is `Milvaion:JobScheduler:`, and it must match `MilvaionConfig:Redis:KeyPrefix` on the API. Messages look like this:

```json
{ "CorrelationId": "0193...", "JobId": "0193...", "OccurrenceId": "0193...", "Reason": "Cancelled by user" }
```

If `CorrelationId` matches a job running on this instance, stop that job and report it as `Cancelled`. Messages for jobs that are not running here can be ignored, because every instance receives every message.

## Delivery guarantees

Delivery is at least once. A job whose ack is lost, for example because the connection dropped or the worker crashed, is delivered again. Make handlers idempotent, or check the occurrence id before repeating side effects.
