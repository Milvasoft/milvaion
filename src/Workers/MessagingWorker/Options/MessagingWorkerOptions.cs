namespace MessagingWorker.Options;

/// <summary>
/// Configuration of the messaging worker: named connections per transport and the limits every job is held to.
/// </summary>
/// <remarks>
/// A job names a connection of its transport (<c>ConnectionName</c>) and may fill or override its fields in the job data
/// (<c>Connection</c>), for example with project secret references such as <c>{{secret:kafka-password}}</c>. The API
/// resolves those references at dispatch, so the worker only ever sees the values.
/// </remarks>
public class MessagingWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "MessagingWorker";

    /// <summary>
    /// Whether job data may carry connection fields of its own. When false, a job can only use the connections configured
    /// here and any <c>Connection</c> in its data is refused. Default: true.
    /// </summary>
    public bool AllowInlineConnections { get; set; } = true;

    /// <summary>
    /// Most messages a single publish job may send. Default: 1000.
    /// </summary>
    public int MaxMessagesPerJob { get; set; } = 1000;

    /// <summary>
    /// Largest body a single message may have, in bytes. Default: 1 MiB.
    /// </summary>
    public int MaxMessageBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Most messages a consume-batch job may return, whatever its own MaxMessages says. Default: 500.
    /// </summary>
    public int MaxConsumeMessages { get; set; } = 500;

    /// <summary>
    /// Longest a consume-batch job may wait for messages, in seconds, whatever its own MaxWaitSeconds says. Default: 300.
    /// </summary>
    public int MaxConsumeWaitSeconds { get; set; } = 300;

    /// <summary>
    /// Approximate limit of the bodies a consume-batch job returns, in bytes. Messages past it are left unread
    /// (not acknowledged, so the broker delivers them again) and the result is marked truncated. Default: 4 MiB.
    /// </summary>
    public long MaxConsumeResultBytes { get; set; } = 4 * 1024 * 1024;

    /// <summary>Named Kafka connections.</summary>
    public Dictionary<string, KafkaConnection> Kafka { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named RabbitMQ (AMQP 0-9-1) connections. Independent of the RabbitMQ that Milvaion itself uses.</summary>
    public Dictionary<string, RabbitMqConnection> RabbitMQ { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Amazon SQS connections.</summary>
    public Dictionary<string, AwsConnection> Sqs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Google Cloud Pub/Sub connections.</summary>
    public Dictionary<string, GcpConnection> PubSub { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Azure Service Bus connections.</summary>
    public Dictionary<string, AzureMessagingConnection> ServiceBus { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Azure Event Hubs connections.</summary>
    public Dictionary<string, AzureMessagingConnection> EventHubs { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named NATS connections.</summary>
    public Dictionary<string, NatsConnectionSettings> Nats { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named MQTT connections.</summary>
    public Dictionary<string, MqttConnection> Mqtt { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Redis connections for stream jobs.</summary>
    public Dictionary<string, RedisConnection> Redis { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Problems with the configuration; empty when it is usable. The worker refuses to start otherwise.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (MaxMessagesPerJob < 1)
            errors.Add($"{SectionKey}:MaxMessagesPerJob must be at least 1.");

        if (MaxMessageBytes < 1)
            errors.Add($"{SectionKey}:MaxMessageBytes must be at least 1.");

        if (MaxConsumeMessages < 1)
            errors.Add($"{SectionKey}:MaxConsumeMessages must be at least 1.");

        if (MaxConsumeWaitSeconds < 1)
            errors.Add($"{SectionKey}:MaxConsumeWaitSeconds must be at least 1.");

        if (MaxConsumeResultBytes < 1)
            errors.Add($"{SectionKey}:MaxConsumeResultBytes must be at least 1.");

        Check(errors, nameof(Kafka), Kafka, c => string.IsNullOrWhiteSpace(c.BootstrapServers) ? "BootstrapServers is required" : null);
        Check(errors, nameof(RabbitMQ), RabbitMQ, c => string.IsNullOrWhiteSpace(c.Uri) && string.IsNullOrWhiteSpace(c.Host) ? "Uri or Host is required" : null);
        Check(errors, nameof(Sqs), Sqs, c => string.IsNullOrWhiteSpace(c.Region) && string.IsNullOrWhiteSpace(c.ServiceUrl) ? "Region or ServiceUrl is required" : null);
        Check(errors, nameof(PubSub), PubSub, c => string.IsNullOrWhiteSpace(c.ProjectId) ? "ProjectId is required" : null);
        Check(errors, nameof(ServiceBus), ServiceBus, c => string.IsNullOrWhiteSpace(c.ConnectionString) && string.IsNullOrWhiteSpace(c.FullyQualifiedNamespace) ? "ConnectionString or FullyQualifiedNamespace is required" : null);
        Check(errors, nameof(EventHubs), EventHubs, c => string.IsNullOrWhiteSpace(c.ConnectionString) && string.IsNullOrWhiteSpace(c.FullyQualifiedNamespace) ? "ConnectionString or FullyQualifiedNamespace is required" : null);
        Check(errors, nameof(Nats), Nats, c => string.IsNullOrWhiteSpace(c.Url) ? "Url is required" : null);
        Check(errors, nameof(Mqtt), Mqtt, c => string.IsNullOrWhiteSpace(c.Host) ? "Host is required" : c.Port is < 0 or > 65535 ? "Port must be between 0 and 65535" : null);
        Check(errors, nameof(Redis), Redis, c => string.IsNullOrWhiteSpace(c.ConnectionString) ? "ConnectionString is required" : null);

        return errors;
    }

    private static void Check<T>(List<string> errors, string transport, Dictionary<string, T> connections, Func<T, string> problem) where T : class
    {
        if (connections == null)
            return;

        foreach (var (name, connection) in connections)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add($"{SectionKey}:{transport} has a connection without a name.");
                continue;
            }

            if (connection == null)
            {
                errors.Add($"{SectionKey}:{transport}:{name} is empty.");
                continue;
            }

            if (problem(connection) is { } message)
                errors.Add($"{SectionKey}:{transport}:{name}: {message}.");
        }
    }
}

/// <summary>
/// Kafka connection. Fields left empty in a job's inline connection keep the named connection's values.
/// </summary>
public class KafkaConnection
{
    /// <summary>Comma-separated host:port list of brokers.</summary>
    [ConnectionEndpoint]
    public string BootstrapServers { get; set; }

    /// <summary>Security protocol: Plaintext, Ssl, SaslPlaintext or SaslSsl. Empty uses the client default (Plaintext).</summary>
    [ConnectionEndpoint]
    public string SecurityProtocol { get; set; }

    /// <summary>SASL mechanism: Plain, ScramSha256, ScramSha512 or OAuthBearer.</summary>
    public string SaslMechanism { get; set; }

    /// <summary>SASL user name. Use a secret reference in job data.</summary>
    public string Username { get; set; }

    /// <summary>SASL password. Use a secret reference in job data.</summary>
    public string Password { get; set; }

    /// <summary>Client id reported to the brokers. Default: milvaion-messaging-worker.</summary>
    public string ClientId { get; set; }

    /// <summary>Further librdkafka properties, for example "ssl.ca.location" or "compression.type".</summary>
    [ConnectionEndpoint]
    public Dictionary<string, string> Properties { get; set; }
}

/// <summary>
/// RabbitMQ (AMQP 0-9-1) connection, separate from the one Milvaion uses internally.
/// </summary>
public class RabbitMqConnection
{
    /// <summary>AMQP URI (amqp:// or amqps://). Wins over Host, Port and VirtualHost.</summary>
    [ConnectionEndpoint]
    public string Uri { get; set; }

    /// <summary>Host name.</summary>
    [ConnectionEndpoint]
    public string Host { get; set; }

    /// <summary>Port. Default: 5672, or 5671 with TLS.</summary>
    [ConnectionEndpoint]
    public int? Port { get; set; }

    /// <summary>Virtual host. Default: "/".</summary>
    [ConnectionEndpoint]
    public string VirtualHost { get; set; }

    /// <summary>User name.</summary>
    public string Username { get; set; }

    /// <summary>Password. Use a secret reference in job data.</summary>
    public string Password { get; set; }

    /// <summary>Whether to connect over TLS.</summary>
    [ConnectionEndpoint]
    public bool? UseTls { get; set; }
}

/// <summary>
/// AWS connection. Without keys the default AWS credential chain (environment, profile, instance or task role) is used.
/// </summary>
public class AwsConnection
{
    /// <summary>Region system name, for example eu-west-1.</summary>
    public string Region { get; set; }

    /// <summary>Access key id. Use a secret reference in job data.</summary>
    public string AccessKeyId { get; set; }

    /// <summary>Secret access key. Use a secret reference in job data.</summary>
    public string SecretAccessKey { get; set; }

    /// <summary>Session token of temporary credentials.</summary>
    public string SessionToken { get; set; }

    /// <summary>Endpoint override, for example a LocalStack URL.</summary>
    [ConnectionEndpoint]
    public string ServiceUrl { get; set; }
}

/// <summary>
/// Google Cloud connection. Without a key the application default credentials are used.
/// </summary>
public class GcpConnection
{
    /// <summary>Project id.</summary>
    public string ProjectId { get; set; }

    /// <summary>Service account key JSON. Use a secret reference in job data.</summary>
    public string CredentialsJson { get; set; }

    /// <summary>Emulator host:port (Pub/Sub emulator). Connects without TLS or credentials.</summary>
    [ConnectionEndpoint]
    public string EmulatorHost { get; set; }
}

/// <summary>
/// Azure Service Bus or Event Hubs connection: a connection string, or a namespace with a service principal or managed identity.
/// </summary>
public class AzureMessagingConnection
{
    /// <summary>Connection string (shared access key). Use a secret reference in job data.</summary>
    public string ConnectionString { get; set; }

    /// <summary>Namespace host, for example contoso.servicebus.windows.net. Used when there is no connection string.</summary>
    [ConnectionEndpoint]
    public string FullyQualifiedNamespace { get; set; }

    /// <summary>Entra tenant id of a service principal.</summary>
    public string TenantId { get; set; }

    /// <summary>Client id of a service principal, or of a user-assigned managed identity when there is no secret.</summary>
    public string ClientId { get; set; }

    /// <summary>Client secret of a service principal. Use a secret reference in job data.</summary>
    public string ClientSecret { get; set; }
}

/// <summary>
/// NATS connection.
/// </summary>
public class NatsConnectionSettings
{
    /// <summary>Server URL, for example nats://nats:4222 (comma-separated for a cluster).</summary>
    [ConnectionEndpoint]
    public string Url { get; set; }

    /// <summary>User name.</summary>
    public string Username { get; set; }

    /// <summary>Password. Use a secret reference in job data.</summary>
    public string Password { get; set; }

    /// <summary>Authentication token. Use a secret reference in job data.</summary>
    public string Token { get; set; }
}

/// <summary>
/// MQTT connection.
/// </summary>
public class MqttConnection
{
    /// <summary>Broker host.</summary>
    [ConnectionEndpoint]
    public string Host { get; set; }

    /// <summary>Broker port. Default: 1883, or 8883 with TLS.</summary>
    [ConnectionEndpoint]
    public int? Port { get; set; }

    /// <summary>Whether to connect over TLS.</summary>
    [ConnectionEndpoint]
    public bool? UseTls { get; set; }

    /// <summary>User name.</summary>
    public string Username { get; set; }

    /// <summary>Password. Use a secret reference in job data.</summary>
    public string Password { get; set; }

    /// <summary>Client id. Default: a unique id per job run.</summary>
    public string ClientId { get; set; }

    /// <summary>Protocol version: 3.1.1 or 5. Default: 5. User properties and content type need 5.</summary>
    public string ProtocolVersion { get; set; }
}

/// <summary>
/// Redis connection for stream jobs. Separate from the Redis Milvaion itself uses.
/// </summary>
public class RedisConnection
{
    /// <summary>StackExchange.Redis configuration string, for example "redis:6379,password=...,ssl=true".</summary>
    public string ConnectionString { get; set; }

    /// <summary>Database number. Default: 0.</summary>
    public int? Database { get; set; }
}

/// <summary>
/// Marks a connection field that says where the connection points. Job data may not change it on a named connection.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConnectionEndpointAttribute : Attribute
{
}
