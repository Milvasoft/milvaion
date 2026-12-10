namespace MessagingWorker.Jobs;

/// <summary>
/// Result of a publish job: every message the transport confirmed.
/// </summary>
public class PublishResult
{
    /// <summary>Transport, for example Kafka.</summary>
    public string Transport { get; set; }

    /// <summary>Topic, queue, exchange, subject or stream the messages went to.</summary>
    public string Destination { get; set; }

    /// <summary>Number of messages published.</summary>
    public int Published { get; set; }

    /// <summary>What the transport reported for each message, in order.</summary>
    public List<PublishedMessage> Messages { get; set; } = [];
}

/// <summary>
/// Delivery confirmation of one message.
/// </summary>
public class PublishedMessage
{
    /// <summary>Position of the message in the job's list.</summary>
    public int Index { get; set; }

    /// <summary>Id the transport assigned or confirmed (SQS/Pub/Sub message id, Redis entry id, JetStream sequence).</summary>
    public string Id { get; set; }

    /// <summary>Kafka partition or Event Hubs partition, when known.</summary>
    public string Partition { get; set; }

    /// <summary>Kafka offset or JetStream sequence, when known.</summary>
    public long? Offset { get; set; }
}

/// <summary>
/// Result of a consume-batch job.
/// </summary>
public class ConsumeResult
{
    /// <summary>Transport, for example Kafka.</summary>
    public string Transport { get; set; }

    /// <summary>Topic, queue or subscription read.</summary>
    public string Source { get; set; }

    /// <summary>Number of messages returned.</summary>
    public int Count { get; set; }

    /// <summary>Whether the job stopped because the result reached the worker's MaxConsumeResultBytes.</summary>
    public bool Truncated { get; set; }

    /// <summary>Why the job stopped reading: MaxMessages, MaxWait, Idle, ResultSize or Empty.</summary>
    public string StopReason { get; set; }

    /// <summary>The messages.</summary>
    public List<ReceivedMessage> Messages { get; set; } = [];
}

/// <summary>
/// One received message.
/// </summary>
public class ReceivedMessage
{
    /// <summary>Body: a string (text or Base64, see BodyEncoding) or parsed JSON.</summary>
    public object Body { get; set; }

    /// <summary>Text, Json or Base64.</summary>
    public string BodyEncoding { get; set; }

    /// <summary>Key, where the transport has one.</summary>
    public string Key { get; set; }

    /// <summary>Message id, where the transport has one.</summary>
    public string MessageId { get; set; }

    /// <summary>Correlation id, where the transport has one.</summary>
    public string CorrelationId { get; set; }

    /// <summary>Content type, where the transport has one.</summary>
    public string ContentType { get; set; }

    /// <summary>Headers, properties or attributes.</summary>
    public Dictionary<string, string> Headers { get; set; }

    /// <summary>When the message was produced or enqueued, if known.</summary>
    public DateTimeOffset? Timestamp { get; set; }

    /// <summary>Transport details: partition, offset, delivery count, redelivered flag and the like.</summary>
    public Dictionary<string, object> Metadata { get; set; }
}
