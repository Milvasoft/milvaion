namespace Milvaion.Application.Interfaces;

/// <summary>
/// The notification channels in effect. Cached in memory and refreshed on every change, on every instance.
/// </summary>
public interface INotificationChannelRegistry
{
    /// <summary>
    /// Returns the channels added in the panel, including disabled ones.
    /// </summary>
    Task<IReadOnlyList<ResolvedNotificationChannel>> GetAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the channel named <paramref name="name"/>, from the panel or the configuration files, or null when there is
    /// no enabled one that carries the messages of <paramref name="projectId"/>.
    /// </summary>
    Task<INotificationChannel> FindAsync(string name, int? projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the panel channels an alert of <paramref name="projectId"/> goes to: those of <paramref name="names"/> that
    /// carry it, and every enabled channel of that project. Each channel appears once.
    /// </summary>
    Task<IReadOnlyList<INotificationChannel>> GetForAlertAsync(IReadOnlyCollection<string> names, int? projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops the cached channels here and on the other instances. Call after a channel changed.
    /// </summary>
    Task InvalidateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A panel channel with its settings decrypted. Holds secrets: never return it from the API or log it.
/// </summary>
public sealed class ResolvedNotificationChannel
{
    /// <summary>Id of the row.</summary>
    public Guid Id { get; init; }

    /// <summary>Project whose messages it carries, or null for all.</summary>
    public int? ProjectId { get; init; }

    /// <summary>Type.</summary>
    public NotificationChannelType Type { get; init; }

    /// <summary>Name.</summary>
    public string Name { get; init; }

    /// <summary>Whether it is switched on.</summary>
    public bool Enabled { get; init; }

    /// <summary>Settings. Null when they could not be decrypted.</summary>
    public NotificationChannelSettings Settings { get; init; }

    /// <summary>The channel itself. Null when the settings could not be decrypted.</summary>
    public INotificationChannel Channel { get; init; }

    /// <summary>True when it sends messages of <paramref name="projectId"/>.</summary>
    public bool Carries(int? projectId) => Enabled && Channel is not null && (ProjectId is null || ProjectId == projectId);
}
