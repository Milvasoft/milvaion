namespace Milvaion.Domain.Enums;

/// <summary>
/// Kinds of notification channels that can be added in the panel.
/// </summary>
public enum NotificationChannelType : byte
{
    /// <summary>E-mail over SMTP.</summary>
    Email = 0,

    /// <summary>Slack incoming webhook.</summary>
    Slack = 1,

    /// <summary>Microsoft Teams incoming webhook.</summary>
    Teams = 2,

    /// <summary>Telegram bot.</summary>
    Telegram = 3,

    /// <summary>Google Chat incoming webhook.</summary>
    GoogleChat = 4,

    /// <summary>Crewhall incoming webhook.</summary>
    Crewhall = 5,

    /// <summary>E-mail through Notifike.</summary>
    Notifike = 6,

    /// <summary>JSON posted to any address, optionally signed.</summary>
    Webhook = 7
}
