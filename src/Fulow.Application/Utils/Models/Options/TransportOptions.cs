using Milvasoft.Fulow.Sdk.Utils.Kafka;

namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// Selects the message broker (<c>FulowConfig:Transport</c>).
/// </summary>
public class TransportOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "FulowConfig:Transport";

    /// <summary>
    /// <see cref="MessageTransportType.RabbitMQ"/> (default), <see cref="MessageTransportType.Kafka"/> or <see cref="MessageTransportType.Postgres"/>.
    /// </summary>
    public MessageTransportType Type { get; set; } = MessageTransportType.RabbitMQ;
}

/// <summary>
/// Kafka settings of the API (<c>FulowConfig:Kafka</c>). Used when <see cref="TransportOptions.Type"/> is Kafka.
/// </summary>
public class KafkaOptions : KafkaSettings
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "FulowConfig:Kafka";

    /// <summary>
    /// Consumer lag at which a topic is reported with a warning (default: 5000).
    /// </summary>
    public long LagWarningThreshold { get; set; } = 5000;

    /// <summary>
    /// Consumer lag at which a topic is reported as critical (default: 10000).
    /// </summary>
    public long LagCriticalThreshold { get; set; } = 10000;
}
