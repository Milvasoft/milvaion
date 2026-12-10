# Messaging Worker

Built-in worker that publishes messages to brokers and reads small batches from them, the publish/consume side of
Kestra's `kafka.Produce`, `amqp.Publish`, `aws.sqs.Publish`, `gcp.pubsub.Publish`, `azure.servicebus`/`eventhubs`,
`nats.Produce`, `mqtt.Publish` and Redis stream tasks.

Every publish job waits for the transport's delivery confirmation (Kafka acks, RabbitMQ publisher confirms, SQS batch
results, Pub/Sub message ids, Service Bus/Event Hubs send, JetStream acks, MQTT QoS 1/2 acks, Redis entry ids) and
returns what each message got. The RabbitMQ and Redis clients here are separate from the connections Milvaion itself uses.

## Jobs

| Job | Does |
| --- | --- |
| `KafkaPublishJob` | Produces to a topic (key, headers, partition, acks) |
| `KafkaConsumeBatchJob` | Reads up to N records with a consumer group, commits their offsets |
| `RabbitMqPublishJob` | Publishes to an exchange / routing key with publisher confirms and `mandatory` |
| `RabbitMqConsumeBatchJob` | `basic.get`s up to N messages from a queue, then acks (or requeues) them |
| `SqsPublishJob` | `SendMessageBatch` in groups of 10; FIFO queues use Key as group id, MessageId as dedup id |
| `SqsConsumeBatchJob` | Long-polls up to N messages, deletes them after reading (optional) |
| `PubSubPublishJob` | Publishes to a Google Cloud Pub/Sub topic (Key = ordering key) |
| `ServiceBusPublishJob` | Sends to a queue or topic in size-limited batches, or schedules them |
| `ServiceBusConsumeBatchJob` | Receives from a queue or subscription: Complete, Abandon or Peek |
| `EventHubsPublishJob` | Sends events, batched by partition key |
| `NatsPublishJob` | Core NATS (confirmed with a server round trip) or JetStream (acked per message) |
| `MqttPublishJob` | MQTT 3.1.1 / 5 with QoS, retain, user properties and content type (5 only) |
| `RedisStreamAddJob` | `XADD` with optional `MAXLEN ~` trimming |

### Messages

Every publish job takes `Messages` (a list) or a single message given by the top-level `Body`, `Key`, `Headers`,
`ContentType`, `MessageId`, `CorrelationId`:

```json
{
  "ConnectionName": "Main",
  "Topic": "orders",
  "Messages": [
    { "Body": { "orderId": 42 }, "Key": "42", "Headers": { "source": "milvaion" } },
    { "Body": "AAEC", "BodyEncoding": "Base64" }
  ]
}
```

- `Body` is text, or JSON sent as its JSON text (content type `application/json` unless set).
- `BodyEncoding: Base64` sends binary payloads.
- Where a transport has no field for content type or ids, they travel as `content-type`, `message-id` and
  `correlation-id` headers. A user header of the same name wins.

| Field | Kafka | RabbitMQ | SQS | Pub/Sub | Service Bus | Event Hubs | NATS | MQTT 5 | Redis |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Key | record key | - | FIFO group id | ordering key | partition key / session id (`KeyAs`) | partition key | - | - | `key` field |
| Headers | headers | headers | string attributes (max 10) | attributes | application properties | properties | headers | user properties | fields |
| ContentType | header | native | attribute | attribute | native | native | header | native | field |
| MessageId | header | native | FIFO dedup id / attribute | attribute | native | native | `Nats-Msg-Id` (JetStream) / header | user property | field |

### Consume batch jobs

`MaxMessages` (default 100), `MaxWaitSeconds` (default 30), `IdleTimeoutSeconds` (stop once nothing arrived for that
long, default 5, 0 = wait the full time) and `BodyFormat` (`Text`, `Json`, `Base64`). The result:

```json
{ "Transport": "SQS", "Source": "https://sqs...", "Count": 2, "StopReason": "Idle", "Truncated": false,
  "Messages": [ { "Body": "...", "BodyEncoding": "Text", "MessageId": "...", "Headers": {}, "Metadata": {} } ] }
```

Messages past the worker's `MaxConsumeResultBytes` are left unacknowledged so the broker delivers them again.

## Connections and secrets

Connections are configured per transport under `MessagingWorker` and picked with `ConnectionName` (a drop-down in the
job form). A job may also fill or override connection fields in `Connection`, with project secret references the API
resolves at dispatch:

```json
{ "ConnectionName": "Main", "Connection": { "Password": "{{secret:kafka-password}}" }, "Topic": "orders", "Body": "hi" }
```

Set `AllowInlineConnections: false` to allow only configured connections. With a single connection of a transport
configured, `ConnectionName` can be left empty.

```json
"MessagingWorker": {
  "AllowInlineConnections": true,
  "MaxMessagesPerJob": 1000,
  "MaxMessageBytes": 1048576,
  "MaxConsumeMessages": 500,
  "MaxConsumeWaitSeconds": 300,
  "MaxConsumeResultBytes": 4194304,
  "Kafka":      { "Main": { "BootstrapServers": "kafka:9092", "SecurityProtocol": "SaslSsl", "SaslMechanism": "ScramSha512", "Username": "svc", "Password": "...", "Properties": { "compression.type": "lz4" } } },
  "RabbitMQ":   { "Events": { "Uri": "amqps://user:pass@broker:5671/vhost" } },
  "Sqs":        { "Aws": { "Region": "eu-west-1" } },
  "PubSub":     { "Gcp": { "ProjectId": "my-project", "CredentialsJson": "" } },
  "ServiceBus": { "Bus": { "FullyQualifiedNamespace": "contoso.servicebus.windows.net", "ClientId": "<managed identity>" } },
  "EventHubs":  { "Hub": { "ConnectionString": "Endpoint=sb://..." } },
  "Nats":       { "Nats": { "Url": "nats://nats:4222" } },
  "Mqtt":       { "Mqtt": { "Host": "mqtt", "Port": 1883, "ProtocolVersion": "5" } },
  "Redis":      { "Streams": { "ConnectionString": "redis:6379", "Database": 0 } }
}
```

AWS connections without keys use the default credential chain; Azure connections without a connection string or client
secret use `DefaultAzureCredential` (managed identity with `ClientId`); Pub/Sub without a key uses application default
credentials, and `EmulatorHost` targets the emulator.

## Running

```bash
docker build -f src/Workers/MessagingWorker/Dockerfile -t milvaion-messaging-worker .
docker run -d --name messaging-worker --network milvaion_milvaion-network milvaion-messaging-worker

cd src/Workers/MessagingWorker && dotnet run
```
