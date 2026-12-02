using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.ConfigurationDtos;
using Milvaion.Application.Dtos.SettingsDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Settings.GetSettings;

/// <summary>
/// Builds the whole settings page in one response: branding and notification rules from the
/// cached runtime settings, plus the status of the configured channels and the channels to pick from.
/// </summary>
/// <param name="settingsProvider"></param>
/// <param name="alertingOptions"></param>
/// <param name="channelRegistry"></param>
public class GetSettingsQueryHandler(ISettingsProvider settingsProvider, IOptions<AlertingOptions> alertingOptions, INotificationChannelRegistry channelRegistry = null) : IInterceptable, IQueryHandler<GetSettingsQuery, SettingsDto>
{
    private readonly ISettingsProvider _settingsProvider = settingsProvider;
    private readonly AlertingOptions _alertingOptions = alertingOptions.Value;

    /// <inheritdoc/>
    public async Task<Response<SettingsDto>> Handle(GetSettingsQuery request, CancellationToken cancellationToken)
    {
        var settings = await _settingsProvider.GetAsync(cancellationToken);

        var rules = (settings.Notifications?.Rules ?? []).Select(r => new NotificationRuleDto
        {
            AlertType = r.AlertType,
            AlertTypeName = r.AlertType.ToString(),
            Enabled = r.Enabled,
            Channels = r.Channels ?? []
        }).ToList();

        // Alert rules apply to the whole installation, so only channels that carry every project's messages can be picked.
        var panelChannels = channelRegistry is null ? [] : await channelRegistry.GetAllAsync(cancellationToken);
        var globalChannels = panelChannels.Where(c => c.ProjectId is null).ToList();

        return Response<SettingsDto>.Success(new SettingsDto
        {
            Branding = settings.Branding,
            Notifications = rules,
            Channels = [.. BuildChannelStatus(), .. globalChannels.Select(c => new AlertChannelStatusDto { Name = c.Name, Enabled = c.Enabled, DefaultTarget = c.Type.ToString() })],
            AvailableChannels = [.. Enum.GetNames<AlertChannelType>(), .. globalChannels.Select(c => c.Name)]
        });
    }

    /// <summary>
    /// Channel availability from appsettings - names match the picker values (the channel
    /// identifiers used in routes), no secrets.
    /// </summary>
    private List<AlertChannelStatusDto> BuildChannelStatus()
    {
        var channels = new List<AlertChannelStatusDto>();

        var channel = _alertingOptions.Channels;

        if (channel == null)
            return channels;

        Add(nameof(AlertChannelType.GoogleChat), channel.GoogleChat.Enabled, channel.GoogleChat.SendOnlyInProduction, channel.GoogleChat.DefaultSpace);
        Add(nameof(AlertChannelType.Slack), channel.Slack.Enabled, channel.Slack.SendOnlyInProduction, channel.Slack.DefaultChannel);
        Add(nameof(AlertChannelType.Teams), channel.Teams.Enabled, channel.Teams.SendOnlyInProduction, channel.Teams.DefaultChannel);
        Add(nameof(AlertChannelType.Email), channel.Email.Enabled, channel.Email.SendOnlyInProduction, channel.Email.DisplayName);
        Add(nameof(AlertChannelType.InternalNotification), true, false, "Dashboard");
        Add(nameof(AlertChannelType.Crewhall), channel.Crewhall.Enabled, channel.Crewhall.SendOnlyInProduction, channel.Crewhall.DefaultChat);

        return channels;

        void Add(string name, bool enabled, bool? sendOnlyInProd, string target) => channels.Add(new AlertChannelStatusDto
        {
            Name = name,
            Enabled = enabled,
            SendOnlyInProduction = sendOnlyInProd ?? _alertingOptions.SendOnlyInProduction,
            DefaultTarget = target
        });
    }
}
