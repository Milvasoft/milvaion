---
id: worker-gateway
title: "Worker Gateway"
sidebar_label: "Worker Gateway"
sidebar_position: 128
description: "Connect Milvaion workers over HTTP with an API key, without RabbitMQ, Kafka or Redis."
keywords: [milvaion worker gateway, http worker, standalone, postgres only, job lease api]
---

# Worker Gateway

With `MilvaionConfig:Transport:Type` set to `Postgres`, workers connect to the API over HTTP instead of to a broker. They need the API's address and an API key, and no access to the database. With `RabbitMQ` the API bridges the gateway to the broker (see [Gateway on RabbitMQ](46-worker-transports.md#gateway-on-rabbitmq)); HTTP workers need `WorkerGateway:RabbitMQ:AllowHttp=true` there. On Kafka the gateway answers `503`.

## API key

Create an API key with the `WorkerGateway.Connect` permission.

- The key receives jobs of its own project only, and only for workers it has registered.
- A worker id belongs to the project that registered it first. Another project gets `409` until the keys of the first one are revoked.
- To serve another [project](41-projects.md), run a worker with a key created in that project, under its own worker id. Moving a job to another project moves it away from gateway workers of the old project; the move plan warns about it.
- A gateway worker shows on the Workers page of its key's project only, marked **Gateway**. Jobs of another project that name it are marked **No worker** and stay queued.
- Status updates and logs about other projects' occurrences are ignored.
- `{{secret:name}}` references and the AI connection of a job are resolved when the job is handed out. Serve the API over HTTPS.
- AI budgets are checked when a job is dispatched and again when it is handed out. A job whose budget runs out while it waits in the queue fails.

## Endpoints

All endpoints are under `/api/v1/worker-gateway`. Send the key in the `X-ApiKey` header, the same one the rest of the API uses. Bodies are JSON. Message bodies are those of the worker protocol.

| Endpoint | Purpose |
|---|---|
| `GET ping` | Checks the key and the gateway |
| `POST register` | Registers a worker instance and declares its queue. Repeat it on every start |
| `POST heartbeat` | Instance heartbeat |
| `POST lease` | `{ workerId, instanceId, maxJobs, waitSeconds, excludedJobTypes }`. Waits up to 30 seconds for a job. `instanceId` makes the instance the holder of the leases, see [fencing](#delivery) |
| `POST renew` | `{ workerId, leases: [{ id, leaseId }] }`. Call it every third of `leaseSeconds` while jobs run. Returns `{ renewed, lost }`: `lost` lists the ids whose leases are gone; stop those runs and do not settle them |
| `POST settle` | `{ workerId, id, leaseId, settlement, retryCount, maxRetries, delaySeconds, exception, status }` |
| `POST status` | Status update of an occurrence |
| `POST status/batch` | Up to 1000 status updates of one worker, as a JSON array. Send the updates that wait while a request is on its way together |
| `POST logs?workerId=` | Up to 1000 log entries |
| `POST cancellations` | `{ workerId, occurrenceIds, waitSeconds }`. Returns occurrences to stop, waiting up to 30 seconds |
| `POST external/registrations` | Up to 500 job registrations of an [external scheduler](18-external-scheduler.md), as a JSON array |
| `POST external/occurrences` | Up to 500 run events of an external scheduler, as a JSON array |

`settlement` is `0` (ack), `1` (requeue), `2` (retry after `delaySeconds`) or `3` (dead letter). `409` means the lease is not held any more: the job is delivered again.

## Delivery

Delivery is at least once. A lease that is not renewed expires after `PostgresTransport:LeaseSeconds`, and the job is delivered again with `redelivered` set. After `PostgresTransport:MaxDeliveries` such deliveries the job becomes a failed occurrence.

Leases are fenced. When another instance takes over a lease that expired while the first instance still ran the job, the
first instance finds the job's id in `lost` on its next renewal, and the gateway refuses its settle and its status updates
for that occurrence. Its body can run until then; [Failure Testing](08-reliability.md#failure-testing) gives the bound.

## .NET workers

Set the transport of the worker SDK to `Http`. The worker then uses no broker and no Redis; other `Worker` settings stay as they are.

```json
"Worker": {
  "WorkerId": "email-worker",
  "Transport": { "Type": "Http" },
  "Http": {
    "BaseUrl": "https://milvaion.example.com",
    "ApiKey": "<api key>"
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Http:BaseUrl` | - | Address of the API, with its base path if it has one |
| `Http:ApiKey` | - | API key. Pass it as `Worker__Http__ApiKey`, not in a committed file |
| `Http:RequestTimeoutSeconds` | `30` | Timeout of a request, on top of the time a long poll waits |
| `Http:LeaseWaitSeconds` | `20` | How long a request for jobs waits for one, at most 30 |

Retries wait in the API, so a failed job holds no slot of the worker. Quartz and Hangfire workers can use `Http` and `Grpc` too: see [External schedulers without a broker](18-external-scheduler.md#without-a-broker).

## gRPC

The same gateway also serves workers over one gRPC stream (HTTP/2) per instance, with jobs and cancellations pushed instead of polled. Enable it with `WorkerGateway:Grpc:Enabled=true` and set the worker transport to `Grpc`; see [Choosing a Worker Transport](46-worker-transports.md) for the settings, the stream and the proxy configuration.

## Other languages

The Node.js, Python, Go, Java, Rust, PHP and Ruby SDKs have the same transport. Set it to `http` and give the base URL and the API key; each SDK's README lists its option names. They also read `MILVAION_BASE_URL` and `MILVAION_API_KEY` from the environment. In Rust it is behind the `http` cargo feature. A PHP worker runs one job at a time, so it asks for cancellations of its running job every 2 seconds instead of waiting for them.
