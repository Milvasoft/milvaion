using Milvasoft.Milvaion.Sdk.Utils.Kafka;

namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Configuration options for worker.
/// </summary>
public class WorkerOptions
{
    public const string SectionKey = "Worker";

    /// <summary>
    /// Unique identifier for this worker (app-level, user-defined).
    /// Example: "test-worker", "email-worker".
    /// Same across all replicas/instances.
    /// </summary>
    public string WorkerId { get; set; } = Environment.MachineName;

    /// <summary>
    /// Unique instance identifier (auto-generated).
    /// Format: {WorkerId}-{shortGuid}
    /// Different for each replica/instance.
    /// Example: "sample-worker-4817786d"
    /// </summary>
    public string InstanceId { get; private set; }

    /// <summary>
    /// Maximum parallel jobs this instance can run simultaneously.
    /// Default: ProcessorCount * 2 (e.g., 8 cores = 16 parallel jobs).
    /// </summary>
    public int MaxParallelJobs { get; set; } = Environment.ProcessorCount * 2;

    /// <summary>
    /// Default maximum execution time allowed for jobs (in seconds).
    /// If a job exceeds this timeout, it will be cancelled and marked as TimedOut.
    /// Default: 3600 seconds (1 hour).
    /// Set to 0 or negative value for no timeout (not recommended).
    /// Can be overridden per job consumer in JobConsumerOptions.
    /// </summary>
    public int ExecutionTimeoutSeconds { get; set; } = 3600; // 1 hour default

    /// <summary>
    /// Maximum time to wait for RabbitMQ and Redis connections at startup (in seconds).
    /// If connections cannot be established within this timeout, the worker process will exit.
    /// Default: 30 seconds. Set to 0 to disable startup validation.
    /// </summary>
    public int StartupConnectionTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Health check options.
    /// </summary>
    public HealthCheckOptions HealthCheck { get; set; } = new();

    /// <summary>
    /// Message broker selection (<c>Worker:Transport:Type</c>): RabbitMQ (default), Kafka, Http or Grpc. RabbitMQ and Kafka must match the API; Http and Grpc need an API on PostgreSQL.
    /// </summary>
    public WorkerTransportSettings Transport { get; set; } = new();

    /// <summary>
    /// RabbitMQ connection settings.
    /// </summary>
    public RabbitMQSettings RabbitMQ { get; set; } = new();

    /// <summary>
    /// Kafka connection and topic settings (<c>Worker:Kafka</c>), used when <see cref="Transport"/> is Kafka.
    /// </summary>
    public KafkaSettings Kafka { get; set; } = new();

    /// <summary>
    /// Whether this worker runs on Kafka.
    /// </summary>
    public bool UsesKafka => Transport?.Type == MessageTransportType.Kafka;

    /// <summary>
    /// Worker gateway settings (<c>Worker:Http</c>), used when <see cref="Transport"/> is Http.
    /// </summary>
    public HttpTransportSettings Http { get; set; } = new();

    /// <summary>
    /// Whether this worker connects to the API over HTTP. It then uses neither a broker nor Redis.
    /// </summary>
    public bool UsesHttp => Transport?.Type == MessageTransportType.Http;

    /// <summary>
    /// gRPC worker gateway settings (<c>Worker:Grpc</c>), used when <see cref="Transport"/> is Grpc.
    /// </summary>
    public GrpcTransportSettings Grpc { get; set; } = new();

    /// <summary>
    /// Whether this worker connects to the API over one gRPC stream. Like HTTP, it then uses neither a broker nor Redis.
    /// </summary>
    public bool UsesGrpc => Transport?.Type == MessageTransportType.Grpc;

    /// <summary>
    /// Whether this worker connects through the API's worker gateway (HTTP or gRPC) instead of a broker.
    /// </summary>
    public bool UsesGateway => UsesHttp || UsesGrpc;

    /// <summary>
    /// Redis connection settings.
    /// </summary>
    public RedisSettings Redis { get; set; } = new();

    /// <summary>
    /// Heartbeat settings.
    /// </summary>
    public HeartbeatSettings Heartbeat { get; set; } = new();

    /// <summary>
    /// Offline resilience settings for local state persistence and sync.
    /// </summary>
    public OfflineResilienceSettings OfflineResilience { get; set; } = new();

    /// <summary>
    /// External scheduler integration options (e.g., Quartz).
    /// </summary>
    public MilvaionExternalSchedulerOptions ExternalScheduler { get; set; } = new();

    /// <summary>
    /// Access to Milvaion files from jobs (<c>Worker:Files</c>), for <c>context.Files</c>.
    /// </summary>
    public WorkerFileSettings Files { get; set; } = new();

    /// <summary>
    /// Access to the project's key/value store from jobs (<c>Worker:Kv</c>), for <c>context.Kv</c>.
    /// </summary>
    public WorkerKvSettings Kv { get; set; } = new();

    /// <summary>
    /// Initializes WorkerOptions.
    /// Note: InstanceId is generated after WorkerId is set from configuration.
    /// </summary>
    public WorkerOptions()
    {
        // Don't call RegenerateInstanceId here!
        // It will use default WorkerId (Environment.MachineName) instead of configured value
    }

    /// <summary>
    /// Generates a unique InstanceId: the WorkerId and 8 random hex digits, for example test-worker-4817786d.
    /// </summary>
    /// <remarks>
    /// The digits used to come from the start of a version 7 GUID, which is the time and changes about once a minute, so two
    /// instances created in one process within a minute got the same id.
    /// </remarks>
    public void RegenerateInstanceId() => InstanceId = $"{WorkerId}-{Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(4))}";

    /// <summary>
    /// Sets the InstanceId explicitly (used when copying from base options).
    /// </summary>
    /// <param name="instanceId">The instance ID to set</param>
    public void SetInstanceId(string instanceId) => InstanceId = instanceId;
}

/// <summary>
/// Message broker selection of a worker.
/// </summary>
public class WorkerTransportSettings
{
    /// <summary>
    /// RabbitMQ (default), Kafka, Http or Grpc.
    /// </summary>
    public MessageTransportType Type { get; set; } = MessageTransportType.RabbitMQ;
}
