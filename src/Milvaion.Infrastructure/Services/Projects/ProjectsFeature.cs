using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Projects;

/// <summary>
/// Default <see cref="IProjectsFeature"/>: the configuration key if it is set, otherwise the switch in the settings row.
/// </summary>
public sealed class ProjectsFeature(IOptionsMonitor<ProjectsOptions> options,
                                    ISettingsProvider settingsProvider,
                                    IServiceScopeFactory scopeFactory,
                                    ILogger<ProjectsFeature> logger) : IProjectsFeature
{
    private const int _unknown = -1;
    private const int _onlyDefault = 0;
    private const int _others = 1;

    private readonly IOptionsMonitor<ProjectsOptions> _options = options;
    private readonly ISettingsProvider _settingsProvider = settingsProvider;
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly ILogger<ProjectsFeature> _logger = logger;

    private int _projectState = _unknown;
    private long _projectStateExpiresAt;
    private int _refreshing;

    /// <inheritdoc/>
    public bool Enabled => _options.CurrentValue.Enabled ?? _settingsProvider.Current?.Projects?.Enabled ?? false;

    /// <inheritdoc/>
    public ProjectsSwitchSource Source
    {
        get
        {
            if (_options.CurrentValue.Enabled.HasValue)
                return ProjectsSwitchSource.Configuration;

            return _settingsProvider.Current?.Projects?.Enabled == true ? ProjectsSwitchSource.Settings : ProjectsSwitchSource.Default;
        }
    }

    /// <inheritdoc/>
    public bool OnlyDefaultProjectExists
    {
        get
        {
            var state = Volatile.Read(ref _projectState);

            if (state == _unknown || Environment.TickCount64 > Volatile.Read(ref _projectStateExpiresAt))
                StartRefresh();

            // Unknown counts as "other projects exist": the filter stays on, which costs time but never shows a row of another project.
            return state == _onlyDefault;
        }
    }

    /// <inheritdoc/>
    public async Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var current = await _settingsProvider.GetAsync(cancellationToken);

        current.Projects ??= new ProjectsSettings();
        current.Projects.Enabled = enabled;

        await _settingsProvider.UpdateAsync(current, cancellationToken);
    }

    /// <inheritdoc/>
    public void InvalidateProjectCount()
    {
        Volatile.Write(ref _projectState, _unknown);
        StartRefresh();
    }

    private void StartRefresh()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
            return;

        _ = Task.Run(RefreshAsync);
    }

    private async Task RefreshAsync()
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();

            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            var others = await dbContext.Projects.AnyAsync(p => p.Id != ProjectDefaults.DefaultProjectId);

            Volatile.Write(ref _projectState, others ? _others : _onlyDefault);
            Volatile.Write(ref _projectStateExpiresAt, Environment.TickCount64 + (Math.Max(1, _options.CurrentValue.CacheSeconds) * 1000L));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not count the projects; the project filter stays on.");
        }
        finally
        {
            Volatile.Write(ref _refreshing, 0);
        }
    }
}
