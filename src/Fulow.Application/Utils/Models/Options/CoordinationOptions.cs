namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// Where the API instances share locks, the schedule, counters and worker state.
/// </summary>
public enum CoordinationType
{
    /// <summary>Redis (default).</summary>
    Redis,

    /// <summary>The application's own PostgreSQL database.</summary>
    Postgres
}

/// <summary>
/// Selects the coordination store (<c>FulowConfig:Coordination</c>). Independent of the message transport.
/// </summary>
public class CoordinationOptions
{
    /// <summary>
    /// Configuration section key.
    /// </summary>
    public const string SectionKey = "FulowConfig:Coordination";

    /// <summary>
    /// <see cref="CoordinationType.Redis"/> (default) or <see cref="CoordinationType.Postgres"/>.
    /// </summary>
    public CoordinationType Type { get; set; } = CoordinationType.Redis;
}
