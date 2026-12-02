namespace Milvaion.Application.Dtos.NotificationChannelDtos;

/// <summary>
/// The panel channels and whether new ones can be saved.
/// </summary>
public class NotificationChannelListDto
{
    /// <summary>
    /// True when the server has an encryption key. Channels cannot be saved without one.
    /// </summary>
    public bool EncryptionConfigured { get; set; }

    /// <summary>
    /// True when the caller may manage the channels of every project and the global ones.
    /// </summary>
    public bool CanManageAllProjects { get; set; }

    /// <summary>
    /// The channels the caller may manage.
    /// </summary>
    public List<NotificationChannelDto> Channels { get; set; } = [];

    /// <summary>
    /// The projects a channel can be limited to.
    /// </summary>
    public List<NotificationChannelProjectDto> Projects { get; set; } = [];
}

/// <summary>
/// A project a channel can be limited to.
/// </summary>
/// <param name="Id">Id.</param>
/// <param name="Name">Name.</param>
public record NotificationChannelProjectDto(int Id, string Name);

/// <summary>
/// Result of a test message. Holds nothing the other side answered.
/// </summary>
public class NotificationChannelTestResultDto
{
    /// <summary>True when the message was accepted.</summary>
    public bool Success { get; set; }

    /// <summary>Sent, Failed or SettingsUnreadable.</summary>
    public string Outcome { get; set; }

    /// <summary>The outcome in words.</summary>
    public string Message { get; set; }
}

/// <summary>
/// A panel channel without its secrets.
/// </summary>
public class NotificationChannelDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Project whose messages it carries, or null for all.</summary>
    public int? ProjectId { get; set; }

    /// <summary>Type.</summary>
    public NotificationChannelType Type { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Whether it is switched on.</summary>
    public bool Enabled { get; set; }

    /// <summary>True when the stored settings cannot be decrypted with the configured keys.</summary>
    public bool SettingsUnreadable { get; set; }

    /// <summary>Settings. The secrets are never filled.</summary>
    public NotificationChannelSettings Settings { get; set; }

    /// <summary>Names of the secrets that are stored, as in the settings.</summary>
    public List<string> StoredSecrets { get; set; } = [];

    /// <summary>
    /// Maps a channel, leaving the secrets out.
    /// </summary>
    public static NotificationChannelDto From(ResolvedNotificationChannel channel)
    {
        var settings = channel.Settings;

        return new NotificationChannelDto
        {
            Id = channel.Id,
            ProjectId = channel.ProjectId,
            Type = channel.Type,
            Name = channel.Name,
            Enabled = channel.Enabled,
            SettingsUnreadable = settings is null,
            StoredSecrets = settings is null ? [] : [.. Secrets(settings).Where(s => !string.IsNullOrEmpty(s.Value)).Select(s => s.Name)],

            // Listed one by one, so a secret added later is not returned by accident.
            Settings = settings is null ? null : new NotificationChannelSettings
            {
                ChatId = settings.ChatId,
                SmtpHost = settings.SmtpHost,
                SmtpPort = settings.SmtpPort,
                UseSsl = settings.UseSsl,
                SmtpUser = settings.SmtpUser,
                From = settings.From,
                DisplayName = settings.DisplayName,
                Recipients = [.. settings.Recipients ?? []],
                BaseUrl = settings.BaseUrl
            }
        };
    }

    private static IEnumerable<(string Name, string Value)> Secrets(NotificationChannelSettings settings) =>
    [
        ("webhookUrl", settings.WebhookUrl),
        ("signingSecret", settings.SigningSecret),
        ("botToken", settings.BotToken),
        ("smtpPassword", settings.SmtpPassword),
        ("apiKey", settings.ApiKey)
    ];
}
