using Milvasoft.Attributes.Annotations;

namespace Milvaion.Application.Dtos.ConfigurationDtos;

/// <summary>
/// Data transfer object for system configuration.
/// </summary>
[Translate]
public class SystemConfigurationDto
{
    /// <summary>
    /// Application version.
    /// </summary>
    public string Version { get; set; }

    /// <summary>
    /// Environment name (Development, Staging, Production).
    /// </summary>
    public string Environment { get; set; }

    /// <summary>
    /// Server hostname.
    /// </summary>
    public string HostName { get; set; }

    /// <summary>
    /// Application startup time.
    /// </summary>
    public DateTime StartupTime { get; set; }

    /// <summary>
    /// Application uptime.
    /// </summary>
    public TimeSpan Uptime { get; set; }

    /// <summary>
    /// System resources (CPU, Memory, Disk).
    /// </summary>
    public SystemResourcesDto SystemResources { get; set; }

    /// <summary>
    /// Job dispatcher configuration.
    /// </summary>
    public JobDispatcherConfigDto JobDispatcher { get; set; }

    /// <summary>
    /// Database configuration.
    /// </summary>
    public DatabaseConfigDto Database { get; set; }

    /// <summary>
    /// Coordination store in use: "Redis" or "Postgres".
    /// </summary>
    public string Coordination { get; set; }

    /// <summary>
    /// Redis configuration. Null when the coordination store is PostgreSQL.
    /// </summary>
    public RedisConfigDto Redis { get; set; }

    /// <summary>
    /// Message transport in use: "RabbitMQ" or "Kafka".
    /// </summary>
    public string Transport { get; set; }

    /// <summary>
    /// RabbitMQ configuration. Null when the transport is Kafka.
    /// </summary>
    public RabbitMQConfigDto RabbitMQ { get; set; }

    /// <summary>
    /// Kafka configuration. Null when the transport is RabbitMQ.
    /// </summary>
    public KafkaConfigDto Kafka { get; set; }

    /// <summary>
    /// Job auto-disable configuration.
    /// </summary>
    public JobAutoDisableOptions JobAutoDisable { get; set; }

    /// <summary>
    /// Arka plan servisleri.
    /// </summary>
    public BackgroundServicesConfigDto BackgroundServices { get; set; }

    /// <summary>
    /// Log ve metrik dışa aktarımı.
    /// </summary>
    public ObservabilityConfigDto Observability { get; set; }

    /// <summary>
    /// Uyarı gönderimi.
    /// </summary>
    public AlertingConfigDto Alerting { get; set; }

    /// <summary>
    /// Api anahtarı imzalama sürümü. Anahtarın kendisi ve imzalama sırrı
    /// gösterilmiyor; yalnızca hangi sürümün geçerli olduğu.
    /// </summary>
    public int ApiKeyVersion { get; set; }
}