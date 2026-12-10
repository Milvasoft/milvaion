using MessagingWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace MessagingWorker.Jobs;

#region Shared

/// <summary>
/// One message to publish.
/// </summary>
public class OutgoingMessage
{
    /// <summary>
    /// Message body. A string is sent as is (or decoded when BodyEncoding is Base64); a JSON object or array is sent as its
    /// JSON text with content type application/json unless ContentType says otherwise.
    /// </summary>
    [Description("Body: text, or a JSON object/array sent as JSON")]
    public object Body { get; set; }

    /// <summary>
    /// How a string body is turned into bytes.
    /// </summary>
    [DefaultValue(MessageBodyEncoding.Text)]
    [Description("Text sends the string as UTF-8; Base64 decodes it first (binary payloads)")]
    public MessageBodyEncoding BodyEncoding { get; set; } = MessageBodyEncoding.Text;

    /// <summary>
    /// Message key. Kafka: record key. SQS FIFO: message group id. Pub/Sub: ordering key. Service Bus: partition or session id.
    /// Event Hubs: partition key. Redis: a "key" field. Ignored by RabbitMQ, NATS and MQTT.
    /// </summary>
    [Description("Key: Kafka key, SQS FIFO group, Pub/Sub ordering key, Service Bus partition/session, Event Hubs partition key")]
    public string Key { get; set; }

    /// <summary>
    /// Headers, properties or attributes, depending on the transport.
    /// </summary>
    [Description("Headers / application properties / attributes")]
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>
    /// Content type, for example application/json. Sent natively where the transport has a field for it, as a
    /// "content-type" header otherwise.
    /// </summary>
    [Description("Content type (e.g. application/json)")]
    public string ContentType { get; set; }

    /// <summary>
    /// Message id. Used for de-duplication where the transport supports it (SQS FIFO, Service Bus, NATS JetStream).
    /// </summary>
    [Description("Message id (used for de-duplication where supported)")]
    public string MessageId { get; set; }

    /// <summary>
    /// Correlation id.
    /// </summary>
    [Description("Correlation id")]
    public string CorrelationId { get; set; }
}

/// <summary>
/// Encoding of a string message body.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MessageBodyEncoding
{
    /// <summary>UTF-8 text.</summary>
    Text,

    /// <summary>Base64 of the raw bytes.</summary>
    Base64
}

/// <summary>
/// How a consume-batch job returns message bodies.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ConsumedBodyFormat
{
    /// <summary>UTF-8 text; bodies that are not valid UTF-8 come back as Base64.</summary>
    Text,

    /// <summary>JSON when the body parses as JSON, text otherwise.</summary>
    Json,

    /// <summary>Always Base64.</summary>
    Base64
}

/// <summary>
/// Fields every publish job shares: the messages. Give either Messages, or a single message with Body and the fields next to it.
/// </summary>
public abstract class PublishJobDataBase
{
    /// <summary>
    /// Messages to publish, in order. When empty, the single message described by Body, Key, Headers, ContentType,
    /// MessageId and CorrelationId is published.
    /// </summary>
    [Description("Messages to publish. Leave empty to publish the single message given by Body and the fields below")]
    public List<OutgoingMessage> Messages { get; set; }

    /// <summary>
    /// Body of a single message. A workflow can map an earlier step's output here.
    /// </summary>
    [Description("Body of a single message (when Messages is empty): text or JSON")]
    public object Body { get; set; }

    /// <summary>
    /// Encoding of the single message's body.
    /// </summary>
    [DefaultValue(MessageBodyEncoding.Text)]
    [Description("Text or Base64 (single message)")]
    public MessageBodyEncoding BodyEncoding { get; set; } = MessageBodyEncoding.Text;

    /// <summary>
    /// Key of the single message.
    /// </summary>
    [Description("Key of the single message")]
    public string Key { get; set; }

    /// <summary>
    /// Headers of the single message.
    /// </summary>
    [Description("Headers of the single message")]
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>
    /// Content type of the single message.
    /// </summary>
    [Description("Content type of the single message")]
    public string ContentType { get; set; }

    /// <summary>
    /// Message id of the single message.
    /// </summary>
    [Description("Message id of the single message")]
    public string MessageId { get; set; }

    /// <summary>
    /// Correlation id of the single message.
    /// </summary>
    [Description("Correlation id of the single message")]
    public string CorrelationId { get; set; }
}

/// <summary>
/// Fields every consume-batch job shares.
/// </summary>
public abstract class ConsumeBatchJobDataBase
{
    /// <summary>
    /// Most messages to return. The worker's MaxConsumeMessages caps it.
    /// </summary>
    [DefaultValue(100)]
    [Range(1, 10000)]
    [Description("Most messages to return")]
    public int MaxMessages { get; set; } = 100;

    /// <summary>
    /// Longest the job waits for messages, in seconds. The worker's MaxConsumeWaitSeconds caps it.
    /// </summary>
    [DefaultValue(30)]
    [Range(1, 3600)]
    [Description("Longest time to wait for messages, in seconds")]
    public int MaxWaitSeconds { get; set; } = 30;

    /// <summary>
    /// Stops early once no message arrived for this many seconds. 0 waits for MaxWaitSeconds or MaxMessages.
    /// </summary>
    [DefaultValue(5)]
    [Description("Stop once no message arrived for this many seconds (0 = use the full wait)")]
    public int IdleTimeoutSeconds { get; set; } = 5;

    /// <summary>
    /// How bodies come back in the result.
    /// </summary>
    [DefaultValue(ConsumedBodyFormat.Text)]
    [Description("Text, Json (parsed when possible) or Base64")]
    public ConsumedBodyFormat BodyFormat { get; set; } = ConsumedBodyFormat.Text;
}

#endregion

#region Kafka

/// <summary>
/// Publishes messages to a Kafka topic and waits for the brokers to acknowledge each one.
/// </summary>
public class KafkaPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the Kafka connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:Kafka";

    /// <summary>
    /// Kafka connection configured on the worker. Optional when Connection is filled or only one is configured.
    /// </summary>
    [Description("Kafka connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>
    /// Connection fields that fill or override the named connection. Use secret references for credentials.
    /// </summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public KafkaConnection Connection { get; set; }

    /// <summary>
    /// Topic to publish to.
    /// </summary>
    [Required]
    [Description("Topic")]
    public string Topic { get; set; }

    /// <summary>
    /// Partition to write to. Empty lets the partitioner choose from the key.
    /// </summary>
    [Description("Partition (empty = chosen by key)")]
    public int? Partition { get; set; }

    /// <summary>
    /// Acknowledgement the producer waits for.
    /// </summary>
    [DefaultValue(KafkaAcks.All)]
    [Description("All (every in-sync replica), Leader, or None")]
    public KafkaAcks Acks { get; set; } = KafkaAcks.All;

    /// <summary>
    /// How long a message may take to be delivered, in seconds.
    /// </summary>
    [DefaultValue(30)]
    [Range(1, 900)]
    [Description("Delivery timeout per message, in seconds")]
    public int DeliveryTimeoutSeconds { get; set; } = 30;
}

/// <summary>
/// Kafka producer acknowledgement.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KafkaAcks
{
    /// <summary>Every in-sync replica.</summary>
    All,

    /// <summary>The partition leader only.</summary>
    Leader,

    /// <summary>No acknowledgement.</summary>
    None
}

/// <summary>
/// Reads up to MaxMessages records from Kafka topics with a consumer group and returns them.
/// </summary>
public class KafkaConsumeBatchJobData : ConsumeBatchJobDataBase
{
    /// <summary>Kafka connection configured on the worker.</summary>
    [Description("Kafka connection configured on the worker")]
    [DynamicEnum(KafkaPublishJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public KafkaConnection Connection { get; set; }

    /// <summary>
    /// Topic, or several separated by commas.
    /// </summary>
    [Required]
    [Description("Topic (comma-separated for several)")]
    public string Topic { get; set; }

    /// <summary>
    /// Consumer group id. Offsets are committed for this group.
    /// </summary>
    [Required]
    [Description("Consumer group id")]
    public string GroupId { get; set; }

    /// <summary>
    /// Where a group without committed offsets starts.
    /// </summary>
    [DefaultValue(KafkaOffsetReset.Earliest)]
    [Description("Where to start without committed offsets: Earliest or Latest")]
    public KafkaOffsetReset AutoOffsetReset { get; set; } = KafkaOffsetReset.Earliest;

    /// <summary>
    /// Commits the offsets of the returned records. False reads without moving the group forward.
    /// </summary>
    [DefaultValue(true)]
    [Description("Commit offsets of the returned records")]
    public bool CommitOffsets { get; set; } = true;
}

/// <summary>
/// Kafka auto offset reset.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum KafkaOffsetReset
{
    /// <summary>Oldest available record.</summary>
    Earliest,

    /// <summary>Only new records.</summary>
    Latest
}

#endregion

#region RabbitMQ

/// <summary>
/// Publishes messages to a RabbitMQ exchange with publisher confirms.
/// </summary>
public class RabbitMqPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the RabbitMQ connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:RabbitMQ";

    /// <summary>RabbitMQ connection configured on the worker.</summary>
    [Description("RabbitMQ connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public RabbitMqConnection Connection { get; set; }

    /// <summary>
    /// Exchange. Empty is the default exchange, which routes to the queue named by RoutingKey.
    /// </summary>
    [Description("Exchange (empty = default exchange)")]
    public string Exchange { get; set; } = "";

    /// <summary>
    /// Routing key; the queue name when publishing to the default exchange.
    /// </summary>
    [Description("Routing key (queue name for the default exchange)")]
    public string RoutingKey { get; set; } = "";

    /// <summary>
    /// Persistent delivery mode, so the broker writes messages to disk.
    /// </summary>
    [DefaultValue(true)]
    [Description("Persistent messages")]
    public bool Persistent { get; set; } = true;

    /// <summary>
    /// Fails the job when the broker cannot route a message to any queue.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail when a message cannot be routed to a queue")]
    public bool Mandatory { get; set; } = true;

    /// <summary>
    /// Message time-to-live in milliseconds. Empty keeps the queue's.
    /// </summary>
    [Description("Message TTL in milliseconds (empty = queue default)")]
    public int? ExpirationMs { get; set; }

    /// <summary>
    /// Message priority (0-9) for priority queues.
    /// </summary>
    [Range(0, 9)]
    [Description("Priority 0-9 (priority queues only)")]
    public int? Priority { get; set; }
}

/// <summary>
/// Reads up to MaxMessages messages from a RabbitMQ queue and returns them.
/// </summary>
public class RabbitMqConsumeBatchJobData : ConsumeBatchJobDataBase
{
    /// <summary>RabbitMQ connection configured on the worker.</summary>
    [Description("RabbitMQ connection configured on the worker")]
    [DynamicEnum(RabbitMqPublishJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public RabbitMqConnection Connection { get; set; }

    /// <summary>Queue to read.</summary>
    [Required]
    [Description("Queue")]
    public string Queue { get; set; }

    /// <summary>
    /// Acknowledges (removes) the returned messages. False puts them back on the queue after reading.
    /// </summary>
    [DefaultValue(true)]
    [Description("Acknowledge (remove) returned messages; false requeues them")]
    public bool Acknowledge { get; set; } = true;
}

#endregion

#region SQS

/// <summary>
/// Sends messages to an Amazon SQS queue in batches of up to ten.
/// </summary>
public class SqsPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the SQS connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:Sqs";

    /// <summary>SQS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public AwsConnection Connection { get; set; }

    /// <summary>
    /// Queue URL, or a queue name to look the URL up.
    /// </summary>
    [Required]
    [Description("Queue URL or queue name")]
    public string Queue { get; set; }

    /// <summary>
    /// Delivery delay in seconds (0-900). Not allowed on FIFO queues.
    /// </summary>
    [Range(0, 900)]
    [Description("Delay in seconds (standard queues only)")]
    public int? DelaySeconds { get; set; }
}

/// <summary>
/// Receives up to MaxMessages messages from an SQS queue and returns them.
/// </summary>
public class SqsConsumeBatchJobData : ConsumeBatchJobDataBase
{
    /// <summary>SQS connection configured on the worker.</summary>
    [Description("AWS connection configured on the worker")]
    [DynamicEnum(SqsPublishJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public AwsConnection Connection { get; set; }

    /// <summary>Queue URL, or a queue name to look the URL up.</summary>
    [Required]
    [Description("Queue URL or queue name")]
    public string Queue { get; set; }

    /// <summary>
    /// Deletes the returned messages. False leaves them to reappear after their visibility timeout.
    /// </summary>
    [DefaultValue(true)]
    [Description("Delete returned messages")]
    public bool DeleteAfterRead { get; set; } = true;

    /// <summary>
    /// Visibility timeout of received messages in seconds. Empty keeps the queue's.
    /// </summary>
    [Range(0, 43200)]
    [Description("Visibility timeout in seconds (empty = queue default)")]
    public int? VisibilityTimeoutSeconds { get; set; }
}

#endregion

#region Pub/Sub

/// <summary>
/// Publishes messages to a Google Cloud Pub/Sub topic.
/// </summary>
public class PubSubPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the Pub/Sub connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:PubSub";

    /// <summary>Pub/Sub connection configured on the worker.</summary>
    [Description("Google Cloud connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for the key JSON")]
    public GcpConnection Connection { get; set; }

    /// <summary>
    /// Topic id, or its full name projects/{project}/topics/{topic}.
    /// </summary>
    [Required]
    [Description("Topic id or projects/{project}/topics/{topic}")]
    public string Topic { get; set; }
}

#endregion

#region Azure

/// <summary>
/// What an Azure Service Bus message's Key becomes.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServiceBusKeyUse
{
    /// <summary>Partition key.</summary>
    PartitionKey,

    /// <summary>Session id (session-enabled entities).</summary>
    SessionId,

    /// <summary>Ignored.</summary>
    None
}

/// <summary>
/// Sends messages to an Azure Service Bus queue or topic.
/// </summary>
public class ServiceBusPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the Service Bus connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:ServiceBus";

    /// <summary>Service Bus connection configured on the worker.</summary>
    [Description("Service Bus connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public AzureMessagingConnection Connection { get; set; }

    /// <summary>Queue or topic name.</summary>
    [Required]
    [Description("Queue or topic")]
    public string EntityPath { get; set; }

    /// <summary>
    /// Subject (label) of every message.
    /// </summary>
    [Description("Subject (label)")]
    public string Subject { get; set; }

    /// <summary>
    /// What each message's Key becomes.
    /// </summary>
    [DefaultValue(ServiceBusKeyUse.PartitionKey)]
    [Description("Message Key becomes the PartitionKey or SessionId")]
    public ServiceBusKeyUse KeyAs { get; set; } = ServiceBusKeyUse.PartitionKey;

    /// <summary>
    /// Time-to-live in seconds. Empty keeps the entity's default.
    /// </summary>
    [Description("Time-to-live in seconds (empty = entity default)")]
    public int? TimeToLiveSeconds { get; set; }

    /// <summary>
    /// Enqueues the messages at this UTC time instead of now.
    /// </summary>
    [Description("Scheduled enqueue time (UTC, empty = now)")]
    public DateTimeOffset? ScheduledEnqueueTimeUtc { get; set; }
}

/// <summary>
/// How a Service Bus consume-batch job settles messages.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServiceBusSettleMode
{
    /// <summary>Receive with a lock and complete (remove) the returned messages.</summary>
    Complete,

    /// <summary>Receive with a lock and abandon the returned messages so they are delivered again.</summary>
    Abandon,

    /// <summary>Peek without locking or removing.</summary>
    Peek
}

/// <summary>
/// Receives up to MaxMessages messages from an Azure Service Bus queue or subscription and returns them.
/// </summary>
public class ServiceBusConsumeBatchJobData : ConsumeBatchJobDataBase
{
    /// <summary>Service Bus connection configured on the worker.</summary>
    [Description("Service Bus connection configured on the worker")]
    [DynamicEnum(ServiceBusPublishJobData.ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public AzureMessagingConnection Connection { get; set; }

    /// <summary>Queue name, or topic name together with SubscriptionName.</summary>
    [Required]
    [Description("Queue, or topic with SubscriptionName")]
    public string EntityPath { get; set; }

    /// <summary>Subscription of the topic. Empty reads EntityPath as a queue.</summary>
    [Description("Subscription (topics only)")]
    public string SubscriptionName { get; set; }

    /// <summary>
    /// How returned messages are settled.
    /// </summary>
    [DefaultValue(ServiceBusSettleMode.Complete)]
    [Description("Complete (remove), Abandon (deliver again) or Peek (no lock)")]
    public ServiceBusSettleMode Mode { get; set; } = ServiceBusSettleMode.Complete;
}

/// <summary>
/// Sends events to an Azure Event Hub in batches.
/// </summary>
public class EventHubsPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the Event Hubs connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:EventHubs";

    /// <summary>Event Hubs connection configured on the worker.</summary>
    [Description("Event Hubs connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public AzureMessagingConnection Connection { get; set; }

    /// <summary>Event hub name.</summary>
    [Required]
    [Description("Event hub")]
    public string EventHubName { get; set; }

    /// <summary>
    /// Partition to send to. Empty lets the service pick, by each message's Key when there is one.
    /// </summary>
    [Description("Partition id (empty = by key or round-robin)")]
    public string PartitionId { get; set; }
}

#endregion

#region NATS, MQTT, Redis

/// <summary>
/// Publishes messages to a NATS subject, optionally through JetStream with acknowledgements.
/// </summary>
public class NatsPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the NATS connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:Nats";

    /// <summary>NATS connection configured on the worker.</summary>
    [Description("NATS connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public NatsConnectionSettings Connection { get; set; }

    /// <summary>Subject.</summary>
    [Required]
    [Description("Subject")]
    public string Subject { get; set; }

    /// <summary>
    /// Publishes through JetStream and waits for the stream's acknowledgement. Core NATS only confirms that the server
    /// received the messages.
    /// </summary>
    [DefaultValue(false)]
    [Description("Publish through JetStream and wait for the stream's acknowledgement")]
    public bool JetStream { get; set; }
}

/// <summary>
/// MQTT quality of service.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum MqttQos
{
    /// <summary>QoS 0: fire and forget, no confirmation.</summary>
    AtMostOnce,

    /// <summary>QoS 1: acknowledged by the broker.</summary>
    AtLeastOnce,

    /// <summary>QoS 2: four-way handshake.</summary>
    ExactlyOnce
}

/// <summary>
/// Publishes messages to an MQTT topic.
/// </summary>
public class MqttPublishJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the MQTT connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:Mqtt";

    /// <summary>MQTT connection configured on the worker.</summary>
    [Description("MQTT connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} for credentials")]
    public MqttConnection Connection { get; set; }

    /// <summary>Topic.</summary>
    [Required]
    [Description("Topic")]
    public string Topic { get; set; }

    /// <summary>
    /// Quality of service. AtMostOnce has no delivery confirmation.
    /// </summary>
    [DefaultValue(MqttQos.AtLeastOnce)]
    [Description("AtMostOnce (QoS 0), AtLeastOnce (QoS 1) or ExactlyOnce (QoS 2)")]
    public MqttQos Qos { get; set; } = MqttQos.AtLeastOnce;

    /// <summary>Retain flag.</summary>
    [DefaultValue(false)]
    [Description("Retain the last message on the topic")]
    public bool Retain { get; set; }

    /// <summary>
    /// Message expiry in seconds (MQTT 5). Empty never expires.
    /// </summary>
    [Description("Message expiry in seconds (MQTT 5)")]
    public int? MessageExpirySeconds { get; set; }
}

/// <summary>
/// Adds entries to a Redis stream (XADD).
/// </summary>
public class RedisStreamAddJobData : PublishJobDataBase
{
    /// <summary>Dynamic enum key of the Redis connection names.</summary>
    public const string ConnectionsKey = "MessagingWorker:Redis";

    /// <summary>Redis connection configured on the worker.</summary>
    [Description("Redis connection configured on the worker")]
    [DynamicEnum(ConnectionsKey)]
    public string ConnectionName { get; set; }

    /// <summary>Connection fields that fill or override the named connection.</summary>
    [Description("Connection fields (override the named connection). Use {{secret:name}} in the connection string")]
    public RedisConnection Connection { get; set; }

    /// <summary>Stream key.</summary>
    [Required]
    [Description("Stream key")]
    public string Stream { get; set; }

    /// <summary>
    /// Field the body is written to. Headers become further fields, as do Key, ContentType, MessageId and CorrelationId.
    /// </summary>
    [DefaultValue("body")]
    [Description("Field that holds the body; headers become further fields")]
    public string BodyField { get; set; } = "body";

    /// <summary>
    /// Trims the stream to about this many entries (MAXLEN ~). Empty does not trim.
    /// </summary>
    [Description("Trim the stream to about this many entries (empty = no trim)")]
    public long? MaxLength { get; set; }
}

#endregion
