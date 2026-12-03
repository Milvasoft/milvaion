using Milvasoft.Interception.Interceptors.Logging;
namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// Settings of a panel notification channel. Each type uses its own part.
/// </summary>
public class NotificationChannelSettings
{
    /// <summary>Incoming webhook of Slack, Teams, Google Chat or Crewhall, or the address of a webhook channel. A secret: it carries the key.</summary>
    [LogMasked]
    public string WebhookUrl { get; set; }

    /// <summary>Webhook: secret the requests are signed with. Optional.</summary>
    [LogMasked]
    public string SigningSecret { get; set; }

    /// <summary>Telegram: bot token. A secret.</summary>
    [LogMasked]
    public string BotToken { get; set; }

    /// <summary>Telegram: chat id, or @name of a public channel.</summary>
    public string ChatId { get; set; }

    /// <summary>E-mail: SMTP server.</summary>
    public string SmtpHost { get; set; }

    /// <summary>E-mail: SMTP port.</summary>
    public int SmtpPort { get; set; } = 587;

    /// <summary>E-mail: encrypt the connection.</summary>
    public bool UseSsl { get; set; } = true;

    /// <summary>E-mail: SMTP user.</summary>
    public string SmtpUser { get; set; }

    /// <summary>E-mail: SMTP password. A secret.</summary>
    [LogMasked]
    public string SmtpPassword { get; set; }

    /// <summary>E-mail: sender address.</summary>
    public string From { get; set; }

    /// <summary>E-mail: sender name.</summary>
    public string DisplayName { get; set; }

    /// <summary>E-mail and Notifike: recipient addresses.</summary>
    public List<string> Recipients { get; set; } = [];

    /// <summary>Notifike: base address of the API.</summary>
    public string BaseUrl { get; set; }

    /// <summary>Notifike: API key. A secret.</summary>
    public string ApiKey { get; set; }
}
