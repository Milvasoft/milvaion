using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Services.Alerting.Channels;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Builds the channel for the settings of a panel channel. The types that exist as alert channels use those.
/// </summary>
public sealed class NotificationChannelFactory(IHttpClientFactory httpClientFactory, Lazy<IMilvaLogger> logger, IOptions<AlertingOptions> alertingOptions)
{
    private const string _target = "default";

    /// <summary>
    /// Builds the channel. One that a project manages itself does not reach private addresses, unless the configuration
    /// allows it: its managers are not trusted with the network the server is in.
    /// </summary>
    public INotificationChannel Create(NotificationChannelType type, string name, NotificationChannelSettings settings, int? projectId)
    {
        if (projectId is null || alertingOptions.Value.AllowPrivateAddressesForProjectChannels)
            return Create(type, name, settings, httpClientFactory);

        var channel = Create(type, name, settings, new ProjectHttpClientFactory(httpClientFactory));

        return type == NotificationChannelType.Email ? new HostCheckedChannel(channel, settings.SmtpHost) : channel;
    }

    private INotificationChannel Create(NotificationChannelType type, string name, NotificationChannelSettings settings, IHttpClientFactory clients) => type switch
    {
        NotificationChannelType.Email => new AlertChannelAdapter(name, new EmailAlertChannel(Options(c => c.Email = Email(settings)), logger), settings.Recipients),
        NotificationChannelType.Slack => new AlertChannelAdapter(name, new SlackAlertChannel(Options(c => c.Slack = new SlackChannelOptions
        {
            Enabled = true,
            DefaultChannel = _target,
            Channels = [new SlackChannelConfig { Channel = _target, WebhookUrl = settings.WebhookUrl }]
        }), clients, logger)),
        NotificationChannelType.Teams => new AlertChannelAdapter(name, new TeamsAlertChannel(Options(c => c.Teams = new TeamsChannelOptions
        {
            Enabled = true,
            DefaultChannel = _target,
            Channels = [new TeamsChannelConfig { Channel = _target, WebhookUrl = settings.WebhookUrl }]
        }), clients, logger)),
        NotificationChannelType.GoogleChat => new AlertChannelAdapter(name, new GoogleChatAlertChannel(Options(c => c.GoogleChat = new GoogleChatChannelOptions
        {
            Enabled = true,
            DefaultSpace = _target,
            Spaces = [new GoogleChatSpaceConfig { Space = _target, WebhookUrl = settings.WebhookUrl }]
        }), clients, logger)),
        NotificationChannelType.Crewhall => new AlertChannelAdapter(name, new CrewhallAlertChannel(Options(c => c.Crewhall = new CrewhallChannelOptions
        {
            Enabled = true,
            DefaultChat = _target,
            Chats = [new CrewhallChatConfig { Chat = _target, WebhookUrl = settings.WebhookUrl }]
        }), clients, logger)),
        NotificationChannelType.Notifike => new AlertChannelAdapter(name, new EmailAlertChannel(Options(c => c.Email = Email(settings)), logger, Notifike(settings, clients)), settings.Recipients),
        NotificationChannelType.Telegram => new TelegramNotificationChannel(name, settings, clients),
        NotificationChannelType.Webhook => new WebhookNotificationChannel(name, settings, clients),
        _ => throw new InvalidOperationException($"Unknown notification channel type {type}.")
    };

    private NotifikeTransport Notifike(NotificationChannelSettings settings, IHttpClientFactory clients) => new(Microsoft.Extensions.Options.Options.Create(new NotifikeOptions
    {
        Enabled = true,
        SendOnlyInProduction = false,
        BaseUrl = settings.BaseUrl,
        ApiKey = settings.ApiKey,
        UseForEmail = true,
        UseForInternalNotifications = false
    }), clients, logger);

    private static EmailChannelOptions Email(NotificationChannelSettings settings) => new()
    {
        Enabled = true,
        DisplayName = settings.DisplayName,
        From = settings.From,
        SenderEmail = string.IsNullOrWhiteSpace(settings.SmtpUser) ? settings.From : settings.SmtpUser,
        SenderPassword = settings.SmtpPassword,
        SmtpHost = settings.SmtpHost,
        SmtpPort = settings.SmtpPort,
        UseSsl = settings.UseSsl,
        DefaultRecipients = settings.Recipients
    };

    // A panel channel is switched on by hand, so the production-only default does not apply to it.
    private static IOptions<AlertingOptions> Options(Action<AlertChannelsOptions> configure)
    {
        var options = new AlertingOptions { SendOnlyInProduction = false };

        configure(options.Channels);

        return Microsoft.Extensions.Options.Options.Create(options);
    }
}
