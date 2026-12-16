# Milvaion Node.js Worker SDK

Run [Milvaion](https://github.com/Milvasoft/milvaion) jobs in Node.js. A Node worker shows up in the dashboard like a .NET worker. The scheduler dispatches jobs to it, and the dashboard shows its live logs, status, retries, cancellation and timeouts.

```bash
npm install @milvasoft/milvaion-worker
```

It requires Node.js 20 or later, and connects to the same message broker and Redis instance as your Milvaion API. The broker is RabbitMQ by default, or Apache Kafka (see [Kafka](#kafka)). A PostgreSQL-only deployment needs neither: the worker talks to the API over HTTP (see [HTTP (PostgreSQL-only mode)](#http-postgresql-only-mode)).

## Quick start

```ts
import { MilvaionWorker, PermanentJobError } from '@milvasoft/milvaion-worker';

const worker = new MilvaionWorker({
  workerId: 'mail-worker',
  rabbitmq: { url: 'amqp://guest:guest@localhost:5672' },
  redis: { url: 'redis://localhost:6379' },
});

worker.addJob<{ to: string; subject: string }>('SendEmailJob', async ctx => {
  const { to, subject } = ctx.data;

  if (!to)
    throw new PermanentJobError('Job data needs "to".'); // no retries, straight to the DLQ

  ctx.log(`Sending "${subject}" to ${to}`);

  const response = await fetch('https://mail.example.com/send', {
    method: 'POST',
    body: JSON.stringify({ to, subject }),
    signal: ctx.signal, // aborted on cancel, timeout or shutdown
  });

  return { status: response.status }; // shown as the occurrence result
});

await worker.start();

process.once('SIGTERM', () => worker.stop().then(() => process.exit(0)));
```

Then create a job in the dashboard: pick the worker `mail-worker` and the job `SendEmailJob`, and set a schedule.

## Jobs

`addJob(name, handler, options?)` registers a handler under the name the dashboard dispatches it by. Names are unique within a worker and matched case-insensitively.

The handler receives a context:

| Member | Description |
|---|---|
| `ctx.data` | Parsed job data, typed by the generic parameter. Data that is not valid JSON fails the job permanently. |
| `ctx.rawData` | Job data as the raw JSON string. |
| `ctx.occurrenceId` | Id of this execution. It stays the same across retries and redeliveries, so you can use it as an idempotency key. |
| `ctx.retryCount` | `0` on the first attempt, then `1`, `2` and so on. |
| `ctx.signal` | An `AbortSignal` that is aborted on cancellation, timeout or worker shutdown. `ctx.signal.reason.kind` says which. |
| `ctx.throwIfAborted()` | Throws if the job has been aborted. Call it inside long loops. |
| `ctx.log` / `debug` / `warn` / `error(message, error?, data?)` | Write to the occurrence log in the dashboard. |
| `ctx.job` | The scheduled job as the API sent it. |
| `ctx.step` / `sleep` / `waitForEvent` | Durable calls. See [Durable execution](#durable-execution). |
| `ctx.resume` | `0` on the first run of an occurrence, then `1`, `2` and so on each time a suspended occurrence is resumed. |

How the handler ends decides the outcome:

| The handler... | Outcome |
|---|---|
| returns a value | `Completed`. A string is stored as-is; anything else is stored as JSON. |
| throws | Retried with exponential backoff. After `maxRetries`, the occurrence is `Failed` and the job goes to the dead letter queue. |
| throws `PermanentJobError` | `Failed` without retrying, and the job goes to the dead letter queue. |
| throws `RetryAfterError` | `Failed` without retrying or dead-lettering, with the requested retry time. See [Retry at a specific time](#retry-at-a-specific-time). |
| runs past its timeout | `TimedOut` |
| is cancelled from the dashboard | `Cancelled` |
| is still running when the worker stops | The job goes back to the queue and runs again. |
| sleeps for longer than 10 s or waits for an event | `Suspended` until the time is reached or the event arrives. See [Durable execution](#durable-execution). |

When a job is aborted, the occurrence settles right away, even if the handler ignores the signal. A handler that ignores it keeps running in the background, though. Pass `ctx.signal` on to `fetch`, streams and timers so the work actually stops.

### Retry at a specific time

When a job knows when it can succeed again, for example an API quota that resets at a fixed time, throw `RetryAfterError` with that time instead of letting it retry with backoff:

```ts
import { RetryAfterError } from '@milvasoft/milvaion-worker';

worker.addJob('YouTubeUploadJob', async ctx => {
  const res = await fetch(uploadUrl, { method: 'POST', body, signal: ctx.signal });

  if (res.status === 403 && (await res.text()).includes('quotaExceeded')) {
    const resetsAt = new Date();
    resetsAt.setUTCHours(11, 0, 0, 0); // the quota resets at 11:00 UTC

    if (resetsAt <= new Date())
      resetsAt.setUTCDate(resetsAt.getUTCDate() + 1);

    throw new RetryAfterError(resetsAt, 'YouTube quota exhausted');
  }
});
```

The worker does not retry the job and does not send it to the dead letter queue. The occurrence ends as `Failed` and reports the requested time to Milvaion.

- In a **workflow step**, Milvaion runs the step again at that time. The workflow's `MaxRetryAfter` setting caps how many times (default 10), and these reruns don't count against `MaxStepRetries`.
- In a **standalone job**, the occurrence ends as `Failed` with no retry.

Only the error the handler throws counts: a `RetryAfterError` wrapped as the `cause` of another error is an ordinary failure. Cancellation and timeout take precedence.

### Durable execution

A job can sleep for hours or wait for an event without holding the worker. Wrap work that must not run twice in `ctx.step`:

```ts
worker.addJob<{ orderId: string }>('OrderJob', async ctx => {
  const chargeId = await ctx.step('charge', () => payments.charge(ctx.data.orderId));

  await ctx.sleep(60 * 60 * 1000); // one hour: the occurrence is suspended and the worker is free

  const approval = await ctx.waitForEvent<{ approvedBy: string }>('order.approved', {
    timeoutMs: 24 * 60 * 60 * 1000,
    correlation: ctx.data.orderId, // only an event with this correlation counts
  });

  if (!approval.received)
    return { status: 'not approved', chargeId };

  await ctx.step('ship', () => shipping.ship(ctx.data.orderId, approval.data!.approvedBy));
});
```

- `ctx.step(name, fn)` runs `fn` once and records its result as JSON (at most 262144 characters). It returns the result as it reads back from JSON, on the first run as well as on later ones.
- `ctx.sleep(ms)` waits in the worker for up to 10 seconds. A longer sleep suspends the occurrence until the time is reached.
- `ctx.waitForEvent(name, { timeoutMs, correlation })` suspends the occurrence until the event arrives (`POST /workflows/events`) or the timeout passes. It returns `{ name, received, payload, data }`: `payload` is the JSON text, `data` the parsed value.

When the occurrence resumes, the handler runs again from the start, and each durable call returns what it recorded before. So:

- The code between durable calls must take the same path on every run: read the clock, random numbers and outside data inside a step. Renaming, reordering or removing durable calls of occurrences that are still suspended fails them permanently (`NonDeterministicReplayError`).
- A suspending call throws `JobSuspendedError`. Do not catch it; if the code does, every later durable call throws it again and the run still ends as `Suspended`.
- Await each durable call before the next one. Calls made in parallel are refused.
- An occurrence makes at most 1000 durable calls.

Every instance of a worker that runs durable jobs must use an SDK version that supports durable execution.

### Job options

| Option | Default | Description |
|---|---|---|
| `maxParallelJobs` | min(10, worker `maxParallelJobs`) | Jobs of this type that may run at once on this instance. RabbitMQ only. |
| `executionTimeoutSeconds` | worker default (3600) | `0` disables the timeout. A timeout set on the job in the dashboard takes precedence. |
| `maxRetries` | 3 | Retries after the first failure |
| `baseRetryDelaySeconds` | 5 | Retry *n* waits `base × 2^(n-1)` seconds |
| `dataSchema` | none | JSON Schema of the job data. The dashboard builds the job data form from it. |
| `resultSchema` | none | JSON Schema of the result |
| `routingPattern` | `{workerId}.{name without "Job"}.*` | RabbitMQ routing pattern. On Kafka it is only reported to the dashboard. |
| `consumerId` | `{name without "Job"}-consumer` | Shown in the dashboard |

`dataSchema` takes a plain JSON Schema object. With [zod](https://zod.dev), `z.toJSONSchema(schema)` produces one.

## Worker options

| Option | Default | Description |
|---|---|---|
| `workerId` | required | Identifies the worker application. Use the same value on every replica. |
| `transport` | `rabbitmq` | `rabbitmq`, `kafka` or `http`. Must match the API's transport (`http` for `Postgres`). |
| `rabbitmq.url`, or `host`, `port`, `username`, `password` and `vhost` | `amqp://guest:guest@localhost:5672/` | |
| `rabbitmq.queueType` | `classic` | Must match the API's `MilvaionConfig:RabbitMQ:QueueType` |
| `kafka` | see [Kafka](#kafka) | Used when `transport` is `kafka` |
| `http` | see [HTTP](#http-postgresql-only-mode) | Used when `transport` is `http` |
| `redis` | `localhost:6379` | `{ url }` or `{ host, port, password, db }`. Pass `false` to disable cancellation (and, on RabbitMQ, registering again when the scheduler forgot the worker). |
| `redis.keyPrefix` | `Milvaion:JobScheduler:` | Must match the API's `MilvaionConfig:Redis:KeyPrefix` |
| `maxParallelJobs` | CPU count × 2 | Capacity reported for this instance |
| `executionTimeoutSeconds` | 3600 | Default job timeout |
| `heartbeatIntervalSeconds` | 30 | |
| `jobHeartbeatIntervalSeconds` | 60 | Keeps long jobs from being flagged as zombies |
| `shutdownTimeoutSeconds` | 30 | How long `stop()` lets running jobs finish |
| `startupTimeoutSeconds` | 30 | How long `start()` waits for the broker and Redis |
| `version` | `npm_package_version` | Shown in the dashboard |
| `logger` | console, at `MILVAION_LOG_LEVEL` (default `info`) | Any object with `debug`, `info`, `warn` and `error` |

For containers, `workerOptionsFromEnv(overrides?)` reads the following variables:

- `MILVAION_WORKER_ID`
- `MILVAION_RABBITMQ_URL`
- `MILVAION_RABBITMQ_QUEUE_TYPE`
- `MILVAION_REDIS_URL` (`false` disables Redis)
- `MILVAION_REDIS_KEY_PREFIX`
- `MILVAION_MAX_PARALLEL_JOBS`
- `MILVAION_EXECUTION_TIMEOUT_SECONDS`
- `MILVAION_HEARTBEAT_INTERVAL_SECONDS`
- `MILVAION_TRANSPORT` (`rabbitmq`, `kafka` or `http`)
- The Kafka variables listed under [Kafka](#kafka)
- The HTTP variables listed under [HTTP](#http-postgresql-only-mode)

## Reliability

- **Reconnects.** If RabbitMQ goes away, the worker reconnects with backoff, then redeclares its queues and registers again. The Kafka client reconnects and rejoins its group on its own, as does Redis.
- **Registering again.** On RabbitMQ a heartbeat gets no answer, so after its heartbeats (at most once every `max(10, heartbeatIntervalSeconds)` seconds) the worker checks in Redis that the scheduler still knows it, and registers again when its worker or instance key is gone, for example after Redis lost its data. Skipped while Redis is disabled or unreachable.
- **Jobs that ignore their signal.** A job is reported `TimedOut` at its timeout (or `Cancelled`) and its message settled even if the handler never looks at `ctx.signal`; the handler is left running in the background with a warning, and its late result or error is only logged. A handler that blocks the event loop with synchronous work cannot be interrupted: no timer fires until it returns, so split long synchronous work or use `worker_threads` inside the handler.
- **At-least-once delivery.** A message is acknowledged only after its outcome has been reported, so a crash makes the job run again. Make handlers idempotent; `ctx.occurrenceId` helps with that.
- **Graceful shutdown.** `stop()` does the following in order:
  1. Stops taking new jobs.
  2. Waits up to `shutdownTimeoutSeconds` for running jobs to finish.
  3. Returns the jobs that are still running to the queue.
  4. Flushes logs and tells the API the instance has left.

## Kafka

Milvaion can run on Apache Kafka instead of RabbitMQ. The API and every worker of a deployment must use the same broker, so switch the API first (`MilvaionConfig:Transport:Type` set to `Kafka`). Then start the worker with `transport: 'kafka'`:

```ts
const worker = new MilvaionWorker({
  workerId: 'mail-worker',
  transport: 'kafka',
  kafka: { brokers: ['kafka-1:9092', 'kafka-2:9092'] },
  redis: { url: 'redis://localhost:6379' },
});
```

Jobs are written the same way on both brokers, and the outcomes are the same. Cancellation still goes through Redis.

| Option | Default | Description |
|---|---|---|
| `kafka.brokers` | `['localhost:9092']` | Bootstrap brokers as `host:port` |
| `kafka.ssl` | off | `true` for TLS with the system CAs, or Node TLS options such as `{ ca, cert, key }` |
| `kafka.sasl` | none | `{ mechanism, username, password }`, where `mechanism` is `plain`, `scram-sha-256` or `scram-sha-512` |
| `kafka.topicPrefix` | none | Prepended to every topic and consumer group, e.g. `prod.`. Must match the API's `TopicPrefix`. Letters, digits, `.`, `_` and `-` only. |
| `kafka.autoCreateTopics` | `true` | Create the worker's topics, and the shared topics it writes to, at startup |
| `kafka.numPartitions` | 12 | Partitions of the topics it creates |
| `kafka.replicationFactor` | -1 | Replication of the topics it creates. -1 uses the broker's default. |
| `kafka.maxInFlightPerPartition` | worker `maxParallelJobs` | Jobs of one partition that may run at the same time |

`workerOptionsFromEnv` reads `MILVAION_KAFKA_BOOTSTRAP_SERVERS` (comma separated; `KAFKA_BOOTSTRAP_SERVERS` also works), `MILVAION_KAFKA_TOPIC_PREFIX`, `MILVAION_KAFKA_SSL`, `MILVAION_KAFKA_SASL_MECHANISM`, `MILVAION_KAFKA_SASL_USERNAME`, `MILVAION_KAFKA_SASL_PASSWORD`, `MILVAION_KAFKA_AUTO_CREATE_TOPICS`, `MILVAION_KAFKA_NUM_PARTITIONS`, `MILVAION_KAFKA_REPLICATION_FACTOR` and `MILVAION_KAFKA_MAX_IN_FLIGHT_PER_PARTITION`.

How it differs from RabbitMQ:

- **Topics.** The worker reads one topic, `milvaion.jobs.{worker}`, where `{worker}` is the worker id in lower case with every character outside `a-z 0-9 . _ -` replaced by `_`. It picks the handler by the job name in the message, so routing patterns do not decide where a job goes.
- **Scaling.** Every instance of a worker joins the consumer group `milvaion.worker.{worker}`. Partitions are shared out between instances, so a topic with 12 partitions serves at most 12 instances. Within an instance, up to `maxParallelJobs` jobs run at once, also from the same partition. Per-job `maxParallelJobs` does not apply.
- **Retries.** A failed attempt is written to `milvaion.jobs.{worker}.retry` with the time it is due, and the instance's slot is free during the wait. Any instance runs it once it is due. A retry never runs early, but it can run late by up to the longest wait queued before it in the same partition.
- **Dead letters.** Failed jobs go to the `milvaion.dlq` topic. A message the worker cannot read at all is forwarded there unchanged.
- **Commits.** A job's record is committed only after its outcome has been reported. Kafka commits a position, not a single message, so a slow job holds back the commit of the records behind it in its partition. After a crash, those records run again even if they had finished. Make handlers idempotent; `ctx.occurrenceId` helps with that.
- **Shutdown.** `stop()` stops fetching, waits for running jobs, writes the records of interrupted jobs back to their topic, commits and leaves the group.
- **Priority.** Kafka has no message priority. Jobs of a partition run in the order the API sent them.

The full design and wire contract is in [KAFKA-TRANSPORT.md](https://github.com/Milvasoft/milvaion/blob/master/docs/githubdocs/KAFKA-TRANSPORT.md).

## HTTP (PostgreSQL-only mode)

When the API runs with `MilvaionConfig:Transport:Type` set to `Postgres`, workers connect to its worker gateway over HTTP instead of to a broker. The worker needs the API's address and an API key with the `WorkerGateway.Connect` permission. It uses no RabbitMQ, Kafka or Redis, and does not connect to them.

```ts
const worker = new MilvaionWorker({
  workerId: 'mail-worker',
  transport: 'http',
  http: {
    baseUrl: 'https://milvaion.example.com',
    apiKey: process.env.MILVAION_API_KEY!,
  },
});
```

Jobs are written the same way as on the brokers, and the outcomes are the same.

| Option | Default | Description |
|---|---|---|
| `http.baseUrl` | required | Address of the API, with its base path if it has one |
| `http.apiKey` | required | API key, sent in the `X-ApiKey` header. Keep it out of committed files. |
| `http.requestTimeoutSeconds` | 30 | Timeout of a request, on top of the time a long poll waits |
| `http.leaseWaitSeconds` | 20 | How long a request for jobs waits for one, at most 30 |

`workerOptionsFromEnv` reads `MILVAION_BASE_URL`, `MILVAION_API_KEY`, `MILVAION_HTTP_REQUEST_TIMEOUT_SECONDS` and `MILVAION_HTTP_LEASE_WAIT_SECONDS`; set `MILVAION_TRANSPORT=http` or pass `{ transport: 'http' }`.

How it differs from the brokers:

- **Registration.** The worker registers on every start, then sends its heartbeat, status updates and logs to the gateway.
- **Leasing.** Jobs are fetched with long polls, only for the instance's free slots. Job types at their own `maxParallelJobs` are left out of the request.
- **Leases.** A leased job is renewed every third of the lease time while it runs. If the worker dies, the lease expires and the API delivers the job again with `redelivered` set. If a lease is lost anyway (`409`), the worker logs it and goes on; the job runs again. If the job is delivered again to this instance while it still runs here, it is not started twice: the running attempt takes over the new lease. If another instance took the lease over, the renewal says so and the worker stops its own run, without reporting or settling it.
- **Retries.** A failed attempt is handed back to the API with its backoff delay, so it holds no slot of the worker while it waits.
- **Cancellation.** Cancellations come from the gateway with long polls, so no Redis is needed.
- **Errors.** Failed requests are retried with a delay; they do not stop the worker. `start()` fails if the gateway cannot be reached within `startupTimeoutSeconds` or refuses the key.
- **Shutdown.** `stop()` stops leasing, waits for running jobs and gives the interrupted ones back to the API.

Serve the API over HTTPS: the key travels with every request. The worker does not follow redirects, so the key is not sent anywhere else.

## How it works

The SDK implements the language-neutral [worker protocol](https://github.com/Milvasoft/milvaion/blob/master/docs/githubdocs/WORKER-PROTOCOL.md): the RabbitMQ queues and message formats the .NET SDK uses. Workers in other languages can be written against the same document. On Kafka it follows [KAFKA-TRANSPORT.md](https://github.com/Milvasoft/milvaion/blob/master/docs/githubdocs/KAFKA-TRANSPORT.md).

## Development

```bash
npm install
npm test          # unit tests, Node 22.6+ (runs TypeScript directly)
MILVAION_KAFKA_BROKERS=localhost:9092 npm test   # also runs the Kafka integration tests
npm run build     # emits dist/
node --experimental-strip-types examples/basic-worker.ts
MILVAION_BASE_URL=http://localhost:5000 MILVAION_API_KEY=... MILVAION_WORKER_ID=node-http-worker node --experimental-strip-types examples/http-worker.ts
```
