namespace Milvaion.Application.Interfaces;

/// <summary>
/// Where the projects switch takes its value from.
/// </summary>
public enum ProjectsSwitchSource
{
    /// <summary>
    /// Nothing set it: projects are off.
    /// </summary>
    Default = 0,

    /// <summary>
    /// The switch in Settings, changed at runtime by a super admin.
    /// </summary>
    Settings = 1,

    /// <summary>
    /// <c>MilvaionConfig:Projects:Enabled</c> in the configuration. It wins over the switch in Settings.
    /// </summary>
    Configuration = 2
}

/// <summary>
/// Whether projects are on. Read on every request, so it answers from memory.
/// </summary>
/// <remarks>
/// <c>MilvaionConfig:Projects:Enabled</c>, when it is set, wins. Otherwise the switch in Settings decides; it is stored
/// in the settings row and every API instance picks up a change at once.
/// </remarks>
public interface IProjectsFeature
{
    /// <summary>
    /// True when projects are on.
    /// </summary>
    bool Enabled { get; }

    /// <summary>
    /// What decided <see cref="Enabled"/>.
    /// </summary>
    ProjectsSwitchSource Source { get; }

    /// <summary>
    /// True when only the Default project exists, so while projects are off every row belongs to it and the project
    /// filter can be left out. False when other projects exist or it is not known yet: their rows must stay hidden.
    /// </summary>
    bool OnlyDefaultProjectExists { get; }

    /// <summary>
    /// Turns the switch in Settings on or off.
    /// </summary>
    Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the cached project count after a project was created or deleted.
    /// </summary>
    void InvalidateProjectCount();
}
