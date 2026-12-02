using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces.Secrets;
using System.Net.Mail;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Rules shared by the notification channel commands. The checks return a message key, or null when there is nothing to report.
/// </summary>
public static partial class NotificationChannelRules
{
    /// <summary>The token is part of an address, so nothing else may be in it.</summary>
    [GeneratedRegex(@"^\d{1,20}:[A-Za-z0-9_-]{20,100}$")]
    private static partial Regex BotTokenPattern();

    [GeneratedRegex(@"^(-?\d{1,20}|@[A-Za-z0-9_]{3,64})$")]
    private static partial Regex ChatIdPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._:\-\[\]]{1,255}$")]
    private static partial Regex HostPattern();

    /// <summary>Validates the name. The names of the configuration channels are taken.</summary>
    public static string ValidateName(string name)
    {
        var trimmed = name?.Trim() ?? string.Empty;

        if (!IdentityProviderRules.NamePattern().IsMatch(trimmed))
            return MessageKey.NotificationChannelInvalidName;

        return Enum.GetNames<AlertChannelType>().Contains(trimmed, StringComparer.OrdinalIgnoreCase) ? MessageKey.NotificationChannelNameReserved : null;
    }

    /// <summary>Validates complete settings, with the kept secrets filled in.</summary>
    public static string Validate(NotificationChannelType type, NotificationChannelSettings settings) => type switch
    {
        NotificationChannelType.Slack or NotificationChannelType.Teams or NotificationChannelType.GoogleChat or NotificationChannelType.Crewhall
            => IsUrl(settings.WebhookUrl, allowHttp: false) ? null : MessageKey.NotificationChannelInvalidWebhook,
        NotificationChannelType.Webhook => IsUrl(settings.WebhookUrl, allowHttp: true) ? null : MessageKey.NotificationChannelInvalidWebhook,
        NotificationChannelType.Telegram => BotTokenPattern().IsMatch(settings.BotToken ?? string.Empty) && ChatIdPattern().IsMatch(settings.ChatId ?? string.Empty)
            ? null
            : MessageKey.NotificationChannelInvalidTelegram,
        NotificationChannelType.Email => HostPattern().IsMatch(settings.SmtpHost ?? string.Empty) && settings.SmtpPort is >= 1 and <= 65535 && IsAddress(settings.From) && AreAddresses(settings.Recipients)
            ? null
            : MessageKey.NotificationChannelInvalidEmail,
        NotificationChannelType.Notifike => IsUrl(settings.BaseUrl, allowHttp: false) && !string.IsNullOrWhiteSpace(settings.ApiKey) && AreAddresses(settings.Recipients)
            ? null
            : MessageKey.NotificationChannelInvalidNotifike,
        _ => MessageKey.NotificationChannelInvalidType
    };

    /// <summary>
    /// Keeps only what <paramref name="type"/> uses. A blank secret is taken from <paramref name="stored"/>, unless it would
    /// be sent to another server than it was entered for: that would hand it to whoever runs that server.
    /// </summary>
    public static NotificationChannelSettings Merge(NotificationChannelType type, NotificationChannelSettings updated, NotificationChannelSettings stored)
    {
        var sameSmtp = stored is not null && string.Equals(stored.SmtpHost, updated.SmtpHost?.Trim(), StringComparison.OrdinalIgnoreCase) && stored.SmtpPort == updated.SmtpPort && stored.UseSsl == updated.UseSsl;
        var sameNotifike = stored is not null && string.Equals(stored.BaseUrl, updated.BaseUrl?.Trim(), StringComparison.OrdinalIgnoreCase);

        var recipients = (updated.Recipients ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        return type switch
        {
            NotificationChannelType.Email => new NotificationChannelSettings
            {
                SmtpHost = updated.SmtpHost?.Trim(),
                SmtpPort = updated.SmtpPort,
                UseSsl = updated.UseSsl,
                SmtpUser = updated.SmtpUser?.Trim(),
                SmtpPassword = Pick(updated.SmtpPassword, sameSmtp ? stored.SmtpPassword : null),
                From = updated.From?.Trim(),
                DisplayName = updated.DisplayName?.Trim(),
                Recipients = recipients
            },
            NotificationChannelType.Notifike => new NotificationChannelSettings
            {
                BaseUrl = updated.BaseUrl?.Trim(),
                ApiKey = Pick(updated.ApiKey, sameNotifike ? stored.ApiKey : null),
                Recipients = recipients
            },
            NotificationChannelType.Telegram => new NotificationChannelSettings
            {
                BotToken = Pick(updated.BotToken?.Trim(), stored?.BotToken),
                ChatId = updated.ChatId?.Trim()
            },
            _ => new NotificationChannelSettings
            {
                WebhookUrl = Pick(updated.WebhookUrl?.Trim(), stored?.WebhookUrl),
                SigningSecret = type == NotificationChannelType.Webhook ? Pick(updated.SigningSecret, stored?.SigningSecret) : null
            }
        };
    }

    /// <summary>
    /// True when the SMTP password that was stored would be lost because the server changed.
    /// </summary>
    public static bool LosesPassword(NotificationChannelSettings merged, NotificationChannelSettings stored)
        => !string.IsNullOrEmpty(stored?.SmtpPassword) && string.IsNullOrEmpty(merged.SmtpPassword);

    /// <summary>Encrypts the settings into <paramref name="channel"/>. Its id and type must already be set.</summary>
    public static void Encrypt(ISecretCipher cipher, NotificationChannel channel, NotificationChannelSettings settings)
        => (channel.EncryptedSettings, channel.KeyId) = cipher.Encrypt(JsonSerializer.Serialize(settings), ContextFor(channel));

    /// <summary>Decrypts the settings of <paramref name="channel"/>.</summary>
    /// <exception cref="InvalidOperationException">The settings do not decrypt. The message never contains them.</exception>
    /// <exception cref="JsonException">The settings are not valid JSON.</exception>
    public static NotificationChannelSettings Decrypt(ISecretCipher cipher, NotificationChannel channel)
        => JsonSerializer.Deserialize<NotificationChannelSettings>(cipher.Decrypt(channel.EncryptedSettings, channel.KeyId, ContextFor(channel)))
           ?? throw new InvalidOperationException("The stored notification channel settings are empty.");

    private static string ContextFor(NotificationChannel channel) => $"milvaion-notification-channel:{channel.Id}:{channel.Type}";

    private static string Pick(string updated, string stored) => string.IsNullOrEmpty(updated) ? stored : updated;

    private static bool IsUrl(string value, bool allowHttp)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || (allowHttp && uri.Scheme == Uri.UriSchemeHttp))
           && string.IsNullOrEmpty(uri.UserInfo);

    private static bool IsAddress(string value) => !string.IsNullOrWhiteSpace(value) && !value.Contains('\n') && !value.Contains('\r') && MailAddress.TryCreate(value, out var address) && address.Address == value;

    private static bool AreAddresses(List<string> values) => values is { Count: > 0 } && values.TrueForAll(IsAddress);
}
