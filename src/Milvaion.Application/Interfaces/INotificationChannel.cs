using Milvaion.Application.Dtos.AlertingDtos;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// A channel that delivers messages: one added in the panel, or one of the alert channels in the configuration files.
/// </summary>
public interface INotificationChannel
{
    /// <summary>
    /// Name that alert rules and approvals refer to.
    /// </summary>
    string Name { get; }

    /// <summary>
    /// The addresses every message goes to, when they may be shown to whoever reads the message or the run: the e-mail
    /// addresses of an e-mail channel. Empty when the address is a secret (a webhook URL, a bot token) or not known.
    /// </summary>
    IReadOnlyList<string> Addresses => [];

    /// <summary>
    /// Sends a message. Reports failures in the result and does not throw for them.
    /// </summary>
    Task<ChannelResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// A message to people, independent of the channel.
/// </summary>
public sealed record NotificationMessage
{
    /// <summary>One line.</summary>
    public string Title { get; init; }

    /// <summary>Plain text.</summary>
    public string Body { get; init; }

    /// <summary>Severity.</summary>
    public AlertSeverity Severity { get; init; } = AlertSeverity.Info;

    /// <summary>What the message is about, for example the alert type.</summary>
    public string Category { get; init; }

    /// <summary>Where it comes from.</summary>
    public string Source { get; init; }

    /// <summary>Absolute address of the page about it.</summary>
    public string Link { get; init; }

    /// <summary>
    /// Further links, shown as buttons. The panel does not store these, so a link that carries a token belongs here and
    /// not in <see cref="Link"/>.
    /// </summary>
    public IReadOnlyList<NotificationAction> Actions { get; init; } = [];

    /// <summary>Project it belongs to. A channel of another project does not send it.</summary>
    public int? ProjectId { get; init; }

    /// <summary>User names, for the panel channel. Empty means everybody who receives this kind of message.</summary>
    public IReadOnlyList<string> Recipients { get; init; } = [];

    /// <summary>When it happened, UTC.</summary>
    public DateTime Timestamp { get; init; } = DateTime.UtcNow;
}

/// <summary>
/// A link in a message.
/// </summary>
/// <param name="Text">Text of the button.</param>
/// <param name="Url">Absolute address.</param>
public sealed record NotificationAction(string Text, string Url);
