using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Domain.JsonModels;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Infrastructure.Services.Alerting;

/// <summary>
/// Orchestrates sending alerts through multiple configured channels.
/// All operations are designed to be non-blocking and resource-efficient.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="AlertNotifier"/> class.
/// </remarks>
public class AlertNotifier(IOptions<AlertingOptions> options,
                           IEnumerable<IAlertChannel> channels,
                           Lazy<IMilvaLogger> logger,
                           ISettingsProvider settingsProvider,
                           INotificationChannelRegistry channelRegistry = null) : IAlertNotifier
{
    private readonly AlertingOptions _options = options.Value;
    private readonly Lazy<IMilvaLogger> _logger = logger;
    private readonly ISettingsProvider _settingsProvider = settingsProvider;
    private readonly INotificationChannelRegistry _channelRegistry = channelRegistry;
    private readonly Dictionary<string, IAlertChannel> _channelMap = channels.ToDictionary(c => c.ChannelName, c => c, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Default timeout for alert operations (10 seconds).
    /// </summary>
    private static readonly TimeSpan _defaultTimeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public async Task<AlertResult> SendAsync(AlertType alertType, AlertPayload payload, CancellationToken cancellationToken = default)
    {
        // Check if alert type is enabled
        if (!IsAlertEnabled(alertType))
            return AlertResult.Skipped($"Alert type '{alertType}' is disabled");

        var routes = GetDeliveryRoutes(alertType);

        // Channels of a project get every enabled alert of it, also without a route.
        if (routes.Count == 0 && payload.ProjectId is null)
            return AlertResult.Skipped($"No routes configured for alert type '{alertType}'");

        // Build full action URL if relative path is provided
        if (!string.IsNullOrWhiteSpace(payload.ActionLink))
            payload.ActionLink = _options.BuildActionUrl(payload.ActionLink);

        var channelResults = new List<ChannelResult>();
        var tasks = new List<Task<ChannelResult>>();

        // Create a linked token with timeout to prevent hanging
        var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        try
        {
            timeoutCts.CancelAfter(_defaultTimeout);

            foreach (var route in routes)
            {
                if (_channelMap.TryGetValue(route, out var channel))
                {
                    tasks.Add(SendToChannelWithTimeoutAsync(channel, alertType, payload, timeoutCts.Token));
                }
            }

            var otherRoutes = routes.Where(route => !_channelMap.ContainsKey(route)).ToList();
            var panelChannels = await GetPanelChannelsAsync(otherRoutes, payload.ProjectId, timeoutCts.Token).ConfigureAwait(false);

            tasks.AddRange(panelChannels.Select(channel => SendToPanelChannelAsync(channel, alertType, payload, timeoutCts.Token)));

            channelResults.AddRange(otherRoutes.Where(route => !panelChannels.Any(channel => string.Equals(channel.Name, route, StringComparison.OrdinalIgnoreCase)))
                                               .Select(route => ChannelResult.Skipped(route, $"Channel '{route}' not registered")));

            if (tasks.Count > 0)
            {
                // Wait for all tasks, don't throw on individual failures
                var results = await Task.WhenAll(tasks).ConfigureAwait(false);
                channelResults.AddRange(results);
            }
        }
        finally
        {
            timeoutCts.Dispose();
        }

        var hasAnySuccess = channelResults.Exists(r => r.Success);

        return hasAnySuccess ? AlertResult.Successful(channelResults) : AlertResult.Failed(channelResults);
    }

    /// <inheritdoc/>
    public void SendFireAndForget(AlertType alertType, AlertPayload payload)
    {
        // Quick check before spawning task
        if (!IsAlertEnabled(alertType))
            return;

        var routes = GetDeliveryRoutes(alertType);

        if (routes.Count == 0 && payload.ProjectId is null)
            return;

        // Fire and forget - spawn task without awaiting
        _ = Task.Run(async () =>
        {
            try
            {
                using var cts = new CancellationTokenSource(_defaultTimeout);
                await SendAsync(alertType, payload, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Silently log, never throw from fire-and-forget
                try
                {
                    _logger.Value.Warning(ex, "Fire-and-forget alert failed for {AlertType}: {Message}", alertType, ex.Message);
                }
                catch
                {
                    // Ignore logging failures
                }
            }
        });
    }

    /// <inheritdoc/>
    public bool IsAlertEnabled(AlertType alertType)
    {
        var rule = FindRule(alertType);

        if (rule != null)
            return rule.Enabled;

        if (_options.Alerts == null || !_options.Alerts.TryGetValue(alertType, out var alertConfig))
            return true;

        return alertConfig.Enabled;
    }

    /// <inheritdoc/>
    public IReadOnlyList<string> GetRoutesForAlert(AlertType alertType)
    {
        // Runtime settings win, then appsettings routes, then the default channel.
        var rule = FindRule(alertType);

        if (rule?.Channels is { Count: > 0 })
            return rule.Channels;

        if (_options.Alerts != null && _options.Alerts.TryGetValue(alertType, out var alertConfig) && alertConfig.Routes?.Count > 0)
            return alertConfig.Routes;

        return string.IsNullOrWhiteSpace(_options.DefaultChannel) ? [] : [_options.DefaultChannel];
    }

    /// <summary>
    /// The runtime rule for an alert, or null when the settings have not been seeded yet or carry
    /// no entry for it - in which case the caller falls back to appsettings.
    /// </summary>
    private NotificationRule FindRule(AlertType alertType) => _settingsProvider.Current?.Notifications?.Rules?.Find(r => r.AlertType == alertType);

    /// <summary>
    /// The routes of the alert plus the panel, which shows every enabled alert.
    /// </summary>
    private IReadOnlyList<string> GetDeliveryRoutes(AlertType alertType)
    {
        const string panel = nameof(AlertChannelType.InternalNotification);

        var routes = GetRoutesForAlert(alertType);

        return !_channelMap.ContainsKey(panel) || routes.Contains(panel, StringComparer.OrdinalIgnoreCase) ? routes : [.. routes, panel];
    }

    /// <summary>
    /// The panel channels for the alert. Without the database the others still deliver.
    /// </summary>
    private async Task<IReadOnlyList<INotificationChannel>> GetPanelChannelsAsync(List<string> names, int? projectId, CancellationToken cancellationToken)
    {
        if (_channelRegistry is null || (names.Count == 0 && projectId is null))
            return [];

        try
        {
            return await _channelRegistry.GetForAlertAsync(names, projectId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Value.Warning(ex, "Failed to read the notification channels: {Message}", ex.Message);
            return [];
        }
    }

    /// <summary>
    /// Sends through a channel added in the panel.
    /// </summary>
    private async Task<ChannelResult> SendToPanelChannelAsync(INotificationChannel channel, AlertType alertType, AlertPayload payload, CancellationToken cancellationToken)
    {
        try
        {
            return await channel.SendAsync(new NotificationMessage
            {
                Title = payload.Title ?? alertType.ToString(),
                Body = payload.Message,
                Severity = payload.Severity,
                Category = alertType.ToString(),
                Source = payload.Source,
                Link = payload.ActionLink,
                ProjectId = payload.ProjectId,
                Timestamp = payload.Timestamp
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Value.Warning(ex, "Failed to send alert through channel {ChannelName}: {Message}", channel.Name, ex.Message);
            return ChannelResult.Failed(channel.Name, ex.Message, ex);
        }
    }

    private async Task<ChannelResult> SendToChannelWithTimeoutAsync(IAlertChannel channel,
                                                                    AlertType alertType,
                                                                    AlertPayload payload,
                                                                    CancellationToken cancellationToken)
    {
        try
        {
            return await channel.SendAsync(alertType, payload, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return ChannelResult.Failed(channel.ChannelName, "Operation timed out or was cancelled");
        }
        catch (Exception ex)
        {
            _logger.Value.Warning(ex, "Failed to send alert through channel {ChannelName}: {Message}", channel.ChannelName, ex.Message);
            return ChannelResult.Failed(channel.ChannelName, ex.Message, ex);
        }
    }
}
