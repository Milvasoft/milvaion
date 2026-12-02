using Microsoft.Extensions.Configuration;
using Milvaion.Application.Dtos.ConfigurationDtos;
using Milvaion.Application.Utils;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using System.Reflection;

namespace Milvaion.Application.Features.Configuration.GetSystemConfiguration;

/// <summary>
/// Handles the system configuration query.
/// </summary>
/// <param name="configuration"></param>
/// <param name="milvaionConfig"></param>
public class GetSystemConfigurationQueryHandler(IConfiguration configuration, MilvaionConfig milvaionConfig) : IInterceptable, IQueryHandler<GetSystemConfigurationQuery, SystemConfigurationDto>
{
    private readonly IConfiguration _configuration = configuration;
    private readonly MilvaionConfig _milvaionConfig = milvaionConfig;
    private static readonly DateTime _startupTime = DateTime.UtcNow;

    /// <inheritdoc/>
    public Task<Response<SystemConfigurationDto>> Handle(GetSystemConfigurationQuery request, CancellationToken cancellationToken)
    {
        var config = new SystemConfigurationDto
        {
            Version = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0",
            Environment = _configuration["ASPNETCORE_ENVIRONMENT"] ?? "Unknown",
            HostName = Environment.MachineName,
            StartupTime = _startupTime,
            Uptime = DateTime.UtcNow - _startupTime,
            SystemResources = GetSystemResources(),
            JobDispatcher = new JobDispatcherConfigDto
            {
                Enabled = _milvaionConfig.JobDispatcher.Enabled,
                PollingIntervalSeconds = _milvaionConfig.JobDispatcher.PollingIntervalSeconds,
                BatchSize = _milvaionConfig.JobDispatcher.BatchSize,
                EnableStartupRecovery = _milvaionConfig.JobDispatcher.EnableStartupRecovery,
                LockTtlSeconds = _milvaionConfig.JobDispatcher.LockTtlSeconds,
            },
            Database = new DatabaseConfigDto
            {
                Provider = "PostgreSQL",
                DatabaseName = ExtractFromConnectionString(_configuration.GetConnectionString("DefaultConnectionString"), "Database") ?? "Unknown",
                Host = ExtractFromConnectionString(_configuration.GetConnectionString("DefaultConnectionString"), "Host") ?? "Unknown"
            },
            Coordination = (_milvaionConfig.Coordination?.Type ?? CoordinationType.Redis).ToString(),
            Redis = _milvaionConfig.Coordination?.Type == CoordinationType.Postgres || _milvaionConfig.Redis == null ? null : new RedisConfigDto
            {
                ConnectionString = GetRedisEndpoints(_milvaionConfig.Redis.ConnectionString),
                Database = _milvaionConfig.Redis.Database,
                ConnectTimeout = _milvaionConfig.Redis.ConnectTimeout,
                DefaultLockTtlSeconds = _milvaionConfig.Redis.DefaultLockTtlSeconds,
                KeyPrefix = _milvaionConfig.Redis.KeyPrefix,
                SyncTimeout = _milvaionConfig.Redis.SyncTimeout
            },
            Transport = (_milvaionConfig.Transport?.Type ?? MessageTransportType.RabbitMQ).ToString(),
            Kafka = _milvaionConfig.Transport?.Type == MessageTransportType.Kafka ? BuildKafkaConfig(_milvaionConfig.Kafka ?? new KafkaOptions()) : null,
            RabbitMQ = (_milvaionConfig.Transport?.Type ?? MessageTransportType.RabbitMQ) != MessageTransportType.RabbitMQ || _milvaionConfig.RabbitMQ == null ? null : new RabbitMQConfigDto
            {
                Host = _milvaionConfig.RabbitMQ.Host,
                Port = _milvaionConfig.RabbitMQ.Port,
                VirtualHost = _milvaionConfig.RabbitMQ.VirtualHost,
                Exchange = WorkerConstant.ExchangeName,
                DeadLetterExchange = WorkerConstant.DeadLetterExchangeName,
                AutoDelete = _milvaionConfig.RabbitMQ.AutoDelete,
                Durable = _milvaionConfig.RabbitMQ.Durable,
                ConnectionTimeout = _milvaionConfig.RabbitMQ.ConnectionTimeout,
                Heartbeat = _milvaionConfig.RabbitMQ.Heartbeat,
                AutomaticRecoveryEnabled = _milvaionConfig.RabbitMQ.AutomaticRecoveryEnabled,
                NetworkRecoveryInterval = _milvaionConfig.RabbitMQ.NetworkRecoveryInterval,
                QueueDepthWarningThreshold = _milvaionConfig.RabbitMQ.QueueDepthWarningThreshold,
                QueueDepthCriticalThreshold = _milvaionConfig.RabbitMQ.QueueDepthCriticalThreshold,
                Queues = new RabbitMQQueuesDto
                {
                    ScheduledJobs = WorkerConstant.Queues.Jobs,
                    WorkerLogs = WorkerConstant.Queues.WorkerLogs,
                    StatusUpdates = WorkerConstant.Queues.StatusUpdates,
                    WorkerHeartbeat = WorkerConstant.Queues.WorkerHeartbeat,
                    WorkerRegistration = WorkerConstant.Queues.WorkerRegistration,
                    FailedOccurrences = WorkerConstant.Queues.FailedOccurrences,
                }
            },
            JobAutoDisable = new JobAutoDisableOptions
            {
                Enabled = _milvaionConfig.JobAutoDisable.Enabled,
                ConsecutiveFailureThreshold = _milvaionConfig.JobAutoDisable.ConsecutiveFailureThreshold,
                FailureWindowMinutes = _milvaionConfig.JobAutoDisable.FailureWindowMinutes,
            },
            ApiKeyVersion = _milvaionConfig.ApiKey?.Version ?? 1,
            BackgroundServices = ReadBackgroundServices(),
            Observability = ReadObservability(),
            Alerting = ReadAlerting()
        };

        return Task.FromResult(Response<SystemConfigurationDto>.Success(config));
    }

    /// <summary>
    /// Kafka settings without credentials.
    /// </summary>
    private static KafkaConfigDto BuildKafkaConfig(KafkaOptions kafka)
    {
        var prefix = kafka.TopicPrefix ?? string.Empty;

        return new KafkaConfigDto
        {
            BootstrapServers = kafka.BootstrapServers,
            SecurityProtocol = kafka.SecurityProtocol.ToString(),
            SaslMechanism = kafka.SecurityProtocol is KafkaSecurityProtocol.SaslPlaintext or KafkaSecurityProtocol.SaslSsl ? kafka.SaslMechanism.ToString() : null,
            TopicPrefix = prefix,
            AutoCreateTopics = kafka.AutoCreateTopics,
            NumPartitions = kafka.NumPartitions,
            ReplicationFactor = kafka.ReplicationFactor,
            LagWarningThreshold = kafka.LagWarningThreshold,
            LagCriticalThreshold = kafka.LagCriticalThreshold,
            ConsumerGroup = KafkaTopicNames.WithPrefix(prefix, KafkaTopicNames.ApiGroup),
            Topics = [.. KafkaTopicNames.SharedTopics(prefix)],
            JobTopicPattern = KafkaTopicNames.Jobs(prefix, "{worker}").Replace("_worker_", "{worker}")
        };
    }

    /// <summary>
    /// Reads the background service settings.
    /// </summary>
    /// <remarks>
    /// These sections have no typed counterpart on <c>MilvaionConfig</c>, so they are read
    /// straight from configuration. The indexer is used rather than the binder because
    /// <c>Get&lt;T&gt;</c> lives in a separate package this project does not reference, and
    /// twenty or so values are not worth taking a dependency for.
    ///
    /// A setting that was never written falls back to the service's own default - a missing
    /// section means "not configured", not "switched off".
    /// </remarks>
    private BackgroundServicesConfigDto ReadBackgroundServices()
    {
        var root = _configuration.GetSection("MilvaionConfig");

        var zombie = root.GetSection("ZombieOccurrenceDetector");
        var logCollector = root.GetSection("LogCollector");
        var statusTracker = root.GetSection("StatusTracker");
        var externalTracker = root.GetSection("ExternalJobTracker");
        var workflowEngine = root.GetSection("WorkflowEngine");

        return new BackgroundServicesConfigDto
        {
            WorkerAutoDiscovery = new ToggleConfigDto
            {
                Enabled = Flag(root.GetSection("WorkerAutoDiscovery"), "Enabled", true)
            },
            ZombieOccurrenceDetector = new ZombieDetectorConfigDto
            {
                Enabled = Flag(zombie, "Enabled", true),
                CheckIntervalSeconds = Num(zombie, "CheckIntervalSeconds", 100),
                ZombieTimeoutMinutes = Num(zombie, "ZombieTimeoutMinutes", 5)
            },
            LogCollector = new BatchServiceConfigDto
            {
                Enabled = Flag(logCollector, "Enabled", true),
                BatchSize = Num(logCollector, "BatchSize", 10000),
                BatchIntervalMs = Num(logCollector, "BatchIntervalMs", 500)
            },
            StatusTracker = new StatusTrackerConfigDto
            {
                Enabled = Flag(statusTracker, "Enabled", true),
                BatchSize = Num(statusTracker, "BatchSize", 5000),
                BatchIntervalMs = Num(statusTracker, "BatchIntervalMs", 100),
                ExecutionLogMaxCount = Num(statusTracker, "ExecutionLogMaxCount", 100)
            },
            FailedOccurrenceHandler = new ToggleConfigDto
            {
                Enabled = Flag(root.GetSection("FailedOccurrenceHandler"), "Enabled", true)
            },
            ExternalJobTracker = new ExternalJobTrackerConfigDto
            {
                Enabled = Flag(externalTracker, "Enabled", true),
                RegistrationBatchSize = Num(externalTracker, "RegistrationBatchSize", 50),
                OccurrenceBatchSize = Num(externalTracker, "OccurrenceBatchSize", 100),
                BatchIntervalMs = Num(externalTracker, "BatchIntervalMs", 500)
            },
            WorkflowEngine = new PollingServiceConfigDto
            {
                Enabled = Flag(workflowEngine, "Enabled", true),
                PollingIntervalSeconds = Num(workflowEngine, "PollingIntervalSeconds", 5)
            }
        };
    }

    /// <summary>
    /// Reads the log and metric export settings.
    /// </summary>
    /// <remarks>
    /// The Seq address is exposed because it carries no credentials; Seq's API key is a
    /// separate setting and never passes through here.
    /// </remarks>
    private ObservabilityConfigDto ReadObservability()
    {
        var root = _configuration.GetSection("MilvaionConfig");

        var seq = root.GetSection("Logging:Seq");
        var otel = root.GetSection("OpenTelemetry");

        return new ObservabilityConfigDto
        {
            Seq = new SeqConfigDto
            {
                Enabled = Flag(seq, "Enabled"),
                Uri = seq["Uri"]
            },
            OpenTelemetry = new OpenTelemetryConfigDto
            {
                Enabled = Flag(otel, "Enabled"),
                ExportPath = otel["ExportPath"],
                Service = otel["Service"],
                Environment = otel["Environment"],
                Job = otel["Job"],
                Instance = otel["Instance"]
            }
        };
    }

    /// <summary>
    /// Reads the alerting settings.
    /// </summary>
    /// <remarks>
    /// Per channel this returns only the status and the <em>name</em> of the default target.
    /// Webhook URLs and SMTP credentials are deliberately left out: anyone who can see this
    /// screen would see the address too, and knowing a webhook URL is the same as being able
    /// to post to that channel.
    /// </remarks>
    private AlertingConfigDto ReadAlerting()
    {
        var alerting = _milvaionConfig.Alerting;

        if (alerting is null)
            return new AlertingConfigDto();

        var channels = new List<AlertChannelStatusDto>();

        // The channel level flag may be left unset, in which case the global setting applies.
        void Add(string name, bool enabled, bool? onlyProduction, string target)
            => channels.Add(new AlertChannelStatusDto
            {
                Name = name,
                Enabled = enabled,
                SendOnlyInProduction = onlyProduction ?? alerting.SendOnlyInProduction,
                DefaultTarget = target
            });

        var c = alerting.Channels;

        if (c is not null)
        {
            if (c.GoogleChat is not null)
                Add("Google Chat", c.GoogleChat.Enabled, c.GoogleChat.SendOnlyInProduction, c.GoogleChat.DefaultSpace);

            if (c.Slack is not null)
                Add("Slack", c.Slack.Enabled, c.Slack.SendOnlyInProduction, c.Slack.DefaultChannel);

            if (c.Teams is not null)
                Add("Microsoft Teams", c.Teams.Enabled, c.Teams.SendOnlyInProduction, c.Teams.DefaultChannel);

            if (c.Email is not null)
                Add("Email", c.Email.Enabled, c.Email.SendOnlyInProduction, c.Email.DisplayName);

            if (c.InternalNotification is not null)
                Add("In-app", c.InternalNotification.Enabled, c.InternalNotification.SendOnlyInProduction, "Dashboard");

            if (c.Crewhall is not null)
                Add("Crewhall", c.Crewhall.Enabled, c.Crewhall.SendOnlyInProduction, c.Crewhall.DefaultChat);
        }

        return new AlertingConfigDto
        {
            MilvaionAppUrl = alerting.MilvaionAppUrl,
            DefaultChannel = alerting.DefaultChannel,
            SendOnlyInProduction = alerting.SendOnlyInProduction,
            Channels = channels,
            ConfiguredAlertCount = alerting.Alerts?.Count ?? 0,
            EnabledAlertCount = alerting.Alerts?.Count(a => a.Value?.Enabled == true) ?? 0
        };
    }

    /// <summary>
    /// Reads a flag from a section, falling back to the default when it is absent or unparseable.
    /// </summary>
    private static bool Flag(IConfigurationSection section, string key, bool fallback = false)
        => bool.TryParse(section[key], out var value) ? value : fallback;

    /// <summary>
    /// Reads a number from a section, falling back to the default when it is absent or unparseable.
    /// </summary>
    private static int Num(IConfigurationSection section, string key, int fallback)
        => int.TryParse(section[key], out var value) ? value : fallback;

    /// <summary>
    /// Reads live resource usage for the configuration payload.
    /// </summary>
    /// <remarks>
    /// The collection itself lives in <see cref="SystemResourceReader"/>, because the resource usage endpoint
    /// needs the same numbers and two copies would have drifted apart the first time either was corrected. The
    /// returned shape is unchanged - the reader's richer sample is mapped back down to the DTO this payload has
    /// always carried.
    /// </remarks>
    private static SystemResourcesDto GetSystemResources() => SystemResourceReader.ToSystemResources(SystemResourceReader.Read());

    /// <summary>
    /// Reduces a Redis connection string to its endpoints. Options such as password= must not leave the server.
    /// </summary>
    internal static string GetRedisEndpoints(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return connectionString;

        var endpoints = connectionString.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                        .Where(part => !part.Contains('=') || part.Contains("://"))
                                        .Select(part => part[(part.LastIndexOf('@') + 1)..]);

        return string.Join(",", endpoints);
    }

    private static string ExtractFromConnectionString(string connectionString, string key)
    {
        if (string.IsNullOrEmpty(connectionString))
            return null;

        var parts = connectionString.Split(';');

        var part = parts.FirstOrDefault(p => p.Trim().StartsWith(key + "=", StringComparison.OrdinalIgnoreCase));

        return part?.Split('=').LastOrDefault()?.Trim();
    }
}
