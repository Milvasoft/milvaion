using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Services.Alerting.Channels;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Builds the channel for the settings of a panel channel. The types that exist as alert channels use those.
/// </summary>
public sealed class NotificationChannelFactory(IHttpClientFactory httpClientFactory, Lazy<IMilvaLogger> logger)
{
    private const string _target = "default";

    /// <summary>
    /// Builds the channel.
    /// </summary>
    public INotificationChannel Create(NotificationChannelType type, string name, NotificationChannelSettings settings) => type switch
    {
        NotificationChannelType.Email => new AlertChannelAdapter(name, new EmailAlertChannel(Options(c => c.Email = Email(settings)), logger)),
        NotificationChannelType.Slack => new AlertChannelAdapter(name, new SlackAlertChannel(Options(c => c.Slack = new SlackChannelOptions
        {
            Enabled = true,
            DefaultChannel = _target,
            Channels = [new SlackChannelConfig { Channel = _target, WebhookUrl = settings.WebhookUrl }]
        }), httpClientFactory, logger)),
        NotificationChannelType.Teams => new AlertChannelAdapter(name, new TeamsAlertChannel(Options(c => c.Teams = new TeamsChannelOptions
        {
            Enabled = true,
            DefaultChannel = _target,
            Channels = [new TeamsChannelConfig { Channel = _target, WebhookUrl = settings.WebhookUrl }]
        }), httpClientFactory, logger)),
        NotificationChannelType.GoogleChat => new AlertChannelAdapter(name, new GoogleChatAlertChannel(Options(c => c.GoogleChat = new GoogleChatChannelOptions
        {
            Enabled = true,
            DefaultSpace = _target,
            Spaces = [new GoogleChatSpaceConfig { Space = _target, WebhookUrl = settings.WebhookUrl }]
        }), httpClientFactory, logger)),
        NotificationChannelType.Crewhall => new AlertChannelAdapter(name, new CrewhallAlertChannel(Options(c => c.Crewhall = new CrewhallChannelOptions
        {
            Enabled = true,
            DefaultChat = _target,
            Chats = [new CrewhallChatConfig { Chat = _target, WebhookUrl = settings.WebhookUrl }]
        }), httpClientFactory, logger)),
        NotificationChannelType.Notifike => new AlertChannelAdapter(name, new EmailAlertChannel(Options(c => c.Email = Email(settings)), logger, Notifike(settings))),
        NotificationChannelType.Telegram => new TelegramNotificationChannel(name, settings, httpClientFactory),
        NotificationChannelType.Webhook => new WebhookNotificationChannel(name, settings, httpClientFactory),
        _ => throw new InvalidOperationException($"Unknown notification channel type {type}.")
    };

    private NotifikeTransport Notifike(NotificationChannelSettings settings) => new(Microsoft.Extensions.Options.Options.Create(new NotifikeOptions
    {
        Enabled = true,
        SendOnlyInProduction = false,
        BaseUrl = settings.BaseUrl,
        ApiKey = settings.ApiKey,
        UseForEmail = true,
        UseForInternalNotifications = false
    }), httpClientFactory, logger);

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
