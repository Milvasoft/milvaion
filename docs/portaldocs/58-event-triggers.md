---
id: event-triggers
title: "Event Triggers"
sidebar_label: "Event Triggers"
sidebar_position: 139.7
description: "Start workflow runs from database changes (PostgreSQL CDC), message brokers (RabbitMQ, Kafka, SQS, Service Bus, MQTT, NATS, Redis Streams, Google Pub/Sub), WebSocket streams and files in SFTP, S3, Azure Blob or Google Cloud Storage."
keywords: [milvaion triggers, postgres cdc, logical replication trigger, mqtt trigger, nats jetstream, redis streams, google pub/sub, websocket trigger, azure blob trigger, gcs trigger, event driven workflow]
---
# Event Triggers

An event trigger starts a run of a workflow when something happens outside Milvaion: a row changes in a database, a message arrives on a broker, a WebSocket server sends something, or a file lands in a folder or bucket. Triggers are set on a workflow's **Triggers** tab, by the API, by the CLI, by [Git sync](#git-sync), or by the [MCP tools](#mcp-tools).

This page covers the kinds that read a stream or a store. Webhooks, flow, polling, email, forms, chat and endpoints are described in [Workflows](20-workflows.md#trigger-kinds).

| Kind | Reads |
|------|-------|
| `Queue` (4) | A queue, topic or subscription of RabbitMQ, Kafka, Amazon SQS, Azure Service Bus, MQTT, NATS (core or JetStream), Redis Streams or Google Pub/Sub |
| `File` (5) | An SFTP folder, an S3 compatible bucket, an Azure Blob container or a Google Cloud Storage bucket |
| `Database` (9) | The logical replication stream of a PostgreSQL database |
| `WebSocket` (10) | The messages a WebSocket server sends |

## Secrets

A trigger never holds a password, key or connection string. Every setting whose name ends in `Secret` (`connectionSecret`, `passwordSecret`, `secretKeySecret` ...) and every value under `secretHeaders` is the **name** of a project secret. The value is read when the trigger connects and is never written to a run's input, a log or an export.

In files (Git sync, `milvaion apply`) these names are written as `secret://name`. A file with a plain value in one of these fields is refused, so a password pasted into a file is never taken for a secret name.

## Delivery and Run Modes

`Queue`, `Database` and `WebSocket` triggers share these settings:

| Setting | Default | Meaning |
|---------|---------|---------|
| `mode` | `perMessage` | `perMessage` starts one run per message. `batch` starts one run for up to `batchSize` messages, with `{ messages: [...], count }` as input. |
| `batchSize` | 10 | Messages read at a time, and the size of a batch. |
| `maxConcurrentRuns` | 5 | Runs of the trigger that may be active at once. When the limit is reached the trigger stops reading, and the broker or database keeps the rest. |
| `bodyFormat` | `json` | `json` parses the body, falling back to text; `text` keeps it as text; `base64` for binary bodies. Not used by `Database`. |

A message is acknowledged only after its run was created. A message whose run could not be created is given back to the broker and comes again. A trigger runs on one Milvaion instance at a time; when that instance stops, another one takes it over.

## Database Changes (PostgreSQL)

A `Database` trigger starts a run for every row inserted, updated or deleted in the chosen tables. It reads the database's logical replication stream (`pgoutput`), so it needs no polling and no triggers in the database.

```json
{
  "engine": "postgres",
  "connectionSecret": "orders-db",
  "tables": ["public.orders", "billing.invoices"],
  "operations": ["insert", "update"],
  "mode": "perMessage",
  "maxConcurrentRuns": 5
}
```

| Setting | Meaning |
|---------|---------|
| `connectionSecret` | Name of a secret holding a PostgreSQL connection string. |
| `tables` | Up to 100 tables, `schema.table` or `table` (schema `public`). |
| `operations` | Any of `insert`, `update`, `delete`, `truncate`. Empty means insert, update and delete. |
| `publication` | Optional. A publication you made yourself; by default the trigger makes `milvaion_<trigger id>` for the tables. |
| `slot` | Optional. A replication slot you made yourself; by default the trigger makes `milvaion_<trigger id>`. |

### What the database needs

- `wal_level = logical` in `postgresql.conf` (or the `rds.logical_replication` / `cloudsql.logical_decoding` flag on managed services), and a restart. A server with another level is refused with a message that names the setting.
- A user with the `REPLICATION` attribute (`rds_replication` on Amazon RDS) that owns the tables or may create a publication on them. `pg_hba.conf` must allow it to connect.
- A free replication slot (`max_replication_slots`).

```sql
ALTER SYSTEM SET wal_level = logical;   -- then restart PostgreSQL
CREATE ROLE milvaion_cdc WITH LOGIN REPLICATION PASSWORD '...';
GRANT SELECT ON public.orders TO milvaion_cdc;
```

### The event

```json
{
  "operation": "update",
  "schema": "public",
  "table": "orders",
  "row": { "id": 42, "total": 120.5, "paid": true },
  "oldRow": { "id": 42 },
  "lsn": "0/1A2B3C4",
  "commitLsn": "0/1A2B3F0",
  "transactionId": 7781,
  "commitTime": "2026-12-16T09:30:00Z",
  "receivedAt": "2026-12-16T09:30:00.120Z"
}
```

`row` is the new row (null for a delete). `oldRow` is sent by PostgreSQL for updates and deletes as the table's `REPLICA IDENTITY` allows: the key columns by default, every column with `REPLICA IDENTITY FULL`. Numbers, booleans and `json`/`jsonb` keep their type; other values come as text. The changes of one transaction arrive after it commits, in order, and share its `commitLsn`.

### Position, slots and clean-up

The slot keeps the position of the last change whose run was created, and the trigger also keeps it as its watermark. After a restart, a deploy or while the trigger is turned off, nothing is lost: it goes on from there.

A slot makes PostgreSQL keep WAL until it is read. So:

- **Turning a trigger off keeps its slot.** WAL grows while it is off; turn it on again or delete it.
- **Deleting a trigger drops the slot and the publication it made.** If the database cannot be reached at that moment, the delete still succeeds and its message names the slot to drop by hand (`SELECT pg_drop_replication_slot('milvaion_...')`).
- Slots and publications you named yourself are never dropped.

**Test** on the Triggers tab checks the connection, the `wal_level` and the slot, and tells whether the slot already exists and where it will go on.

## Message Brokers

A `Queue` trigger reads from one of these brokers. `queue` is the queue, topic, subject, stream key or subscription.

| `broker` | `queue` is | Connection | Notes |
|----------|-----------|------------|-------|
| `rabbitmq` | a queue | `connectionSecret`: AMQP URI | |
| `kafka` | a topic | `bootstrapServers`, `username`, `passwordSecret`, `saslMechanism` | `groupId` is the consumer group. |
| `sqs` | a queue URL | `region`, `username` (access key id), `passwordSecret`, optional `serviceUrl` | |
| `serviceBus` | a queue or topic | `connectionSecret` | `subscription` for a topic. |
| `mqtt` | a topic filter (`+` and `#` allowed) | `url` (`mqtt://` or `mqtts://`), optional `username` and `passwordSecret` | `qos` 0, 1 or 2 (default 1). The client id is `groupId`, or one per trigger; with a persistent session the broker keeps QoS 1/2 messages while the trigger is away. |
| `nats` | a subject (`*` and `>` allowed) | `url` (`nats://`, several servers separated by commas), optional `username` and `passwordSecret` | Without `stream`: core NATS, only messages published while the trigger is connected. With `stream`: a JetStream durable consumer (`groupId`, or one per trigger) that keeps its place and redelivers what was not acknowledged. |
| `redisStreams` | a stream key | `connectionSecret`: `host:port,password=...` or `redis://` | A consumer group (`groupId`, or one per trigger) made at the end of the stream; entries read but not acknowledged are read again after a restart. |
| `pubsub` | a subscription id or `projects/p/subscriptions/s` | `projectId`, `connectionSecret`: a service account JSON key | `serviceUrl` points at an emulator (`http://...`, no key needed). Message attributes become headers. |

The event of a message is `{ messageId, body, headers, broker, queue, receivedAt }`; the headers hold the MQTT `topic`, the NATS `subject`, the Redis `stream`, or the Pub/Sub attributes.

## WebSocket

A `WebSocket` trigger keeps a connection open to a server and starts a run for every message it sends.

```json
{
  "url": "wss://stream.example.com/v1/prices",
  "headers": { "X-Client": "milvaion" },
  "secretHeaders": { "Authorization": "price-feed-token" },
  "initialMessages": ["{\"op\":\"subscribe\",\"channel\":\"prices\"}"],
  "subprotocol": "v1",
  "reconnectMinSeconds": 1,
  "reconnectMaxSeconds": 60
}
```

- `secretHeaders` maps a header to a secret name; the value is sent, never stored.
- `initialMessages` are sent after every connect, so subscriptions come back after a reconnect.
- When the connection drops, the trigger reconnects with exponential backoff between `reconnectMinSeconds` and `reconnectMaxSeconds` (with jitter). While it cannot connect, the reason is shown as the trigger's last error; it clears once it is connected again.
- The event is `{ body, binary, url, connectedAt }`. A binary message comes base64 encoded.

Messages sent while the trigger is not connected are lost: WebSocket has no acknowledgements. Use a broker when every message matters.

## Files in Cloud Storage

`File` triggers check a location every `intervalSeconds` and start a run for every new file that matches `pattern` (`*.csv`, `**/*.json` with `recursive`). Besides `sftp` and `s3`:

| `protocol` | `bucket` is | Connection |
|------------|-------------|------------|
| `azureBlob` | a container | `connectionSecret`: the storage account's connection string |
| `gcs` | a bucket | `connectionSecret`: a service account JSON key; or `serviceUrl` for an emulator |

`prefix` limits the search to a folder. `afterProcessing` is `none`, `delete` or `move` (with `moveTo`). The event is `{ protocol, bucket, path, relativePath, name, size, modifiedAt, etag }`.

## Git Sync

With Git sync turned on for a project, every trigger is a file in the `triggers` folder, named after the trigger, next to the `workflows` folder:

```json
{
  "kind": "trigger",
  "id": "8a1f...",
  "workflowId": "c41b...",
  "name": "orders-cdc",
  "triggerKind": "Database",
  "isEnabled": true,
  "rateLimitPerMinute": 60,
  "config": {
    "connectionSecret": "secret://orders-db",
    "tables": ["public.orders"],
    "operations": ["insert", "update"]
  }
}
```

Secret fields are always `secret://name`. A pull refuses a trigger file with a plain value in a secret field, or whose workflow is neither in the repository nor on the server. Triggers are applied after their workflows. A webhook's token is never in the file: a webhook made by a pull gets a new token, shown on the Triggers tab.

## CLI

`milvaion apply` manages triggers in the `triggers` list of a `kind: Workflow` document. Besides webhooks, any kind can be given with `kind` and `config`:

```yaml
  triggers:
    - name: orders-cdc
      kind: Database
      config:
        connectionSecret: secret://orders-db
        tables: [public.orders]
        operations: [insert, update]
    - name: sensor-feed
      kind: Queue
      config:
        broker: mqtt
        url: mqtts://broker.example.com
        queue: plant/+/temperature
        passwordSecret: secret://mqtt-password
```

`milvaion export` writes secret fields as `secret://name`, and `apply` refuses a plain value in them. A trigger whose `kind` changes is deleted and made again; a change of `config` updates it in place.

## MCP Tools

| Tool | What it does | Permission |
|------|--------------|------------|
| `list_triggers` | The triggers of a workflow, with their state and last error | `WorkflowManagement.Detail` |
| `create_trigger` | Creates a trigger: name, `kind` (`Queue`, `Database`, `WebSocket` ...), `config` and `secretName`. Checked like the API; answers the webhook token once | `WorkflowManagement.Update` and `WorkflowManagement.Trigger` |
| `update_trigger` | Changes the name, on/off, config, secret, rate limit or response timeout; `resetState` starts it over | `WorkflowManagement.Update` and `WorkflowManagement.Trigger` |
| `delete_trigger` | Deletes a trigger; for a database trigger also drops its slot and publication | `WorkflowManagement.Update` |

The tools take secret names, never values.

## Related Topics

- [Workflows](20-workflows.md#trigger-kinds)
- [Jobs and Workflows as Code](29-jobs-as-code.md)
- [MCP Server](25-mcp-server.md)
- [Connectors](39-connectors.md#connector-triggers)
