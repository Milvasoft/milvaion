using Milvaion.Application.Dtos.NotificationChannelDtos;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Describes the channels of the configuration file for the panel, without their secrets.
/// </summary>
public static class ConfiguredNotificationChannels
{
    /// <summary>
    /// The configuration channels in a fixed order, with the enabled alerts that route to each. The values are taken one by
    /// one, so a secret added to the options later is not returned by accident.
    /// </summary>
    /// <param name="options">The alerting options.</param>
    /// <param name="notifier">Resolves which alerts are enabled and where they go. Without it no alert is listed as a user.</param>
    public static List<ConfiguredNotificationChannelDto> Describe(AlertingOptions options, IAlertNotifier notifier)
    {
        var channels = options?.Channels;

        if (channels is null)
            return [];

        var routes = notifier is null
            ? []
            : Enum.GetValues<AlertType>().Where(a => a != AlertType.All && notifier.IsAlertEnabled(a))
                                         .Select(a => (Alert: a.ToString(), Routes: notifier.GetRoutesForAlert(a) ?? []))
                                         .ToList();

        return
        [
            Describe(nameof(AlertChannelType.Email), channels.Email, Target(channels.Email?.DisplayName, channels.Email?.From)),
            Describe(nameof(AlertChannelType.Slack), channels.Slack, channels.Slack?.DefaultChannel),
            Describe(nameof(AlertChannelType.Teams), channels.Teams, channels.Teams?.DefaultChannel),
            Describe(nameof(AlertChannelType.GoogleChat), channels.GoogleChat, channels.GoogleChat?.DefaultSpace),
            Describe(nameof(AlertChannelType.Crewhall), channels.Crewhall, channels.Crewhall?.DefaultChat),

            // The dashboard is always on: every enabled alert appears there whatever the rules and the configuration say.
            new()
            {
                Name = nameof(AlertChannelType.InternalNotification),
                Enabled = true,
                SendOnlyInProduction = false,
                DefaultTarget = "Dashboard",
                AlwaysOn = true,
                UsedByAlerts = [.. routes.Select(r => r.Alert)]
            }
        ];

        ConfiguredNotificationChannelDto Describe(string name, ChannelConfigBase channel, string target) => new()
        {
            Name = name,
            Enabled = channel?.Enabled == true,
            SendOnlyInProduction = channel?.SendOnlyInProduction ?? options.SendOnlyInProduction,
            DefaultTarget = target,
            UsedByAlerts = [.. routes.Where(r => r.Routes.Contains(name, StringComparer.OrdinalIgnoreCase)).Select(r => r.Alert)]
        };
    }

    private static string Target(string displayName, string from) => string.IsNullOrWhiteSpace(displayName) ? from : displayName;
}
