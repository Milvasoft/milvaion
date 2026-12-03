using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Sends messages through an existing alert channel.
/// </summary>
/// <param name="name">Name of the channel.</param>
/// <param name="channel"></param>
/// <param name="addresses">The e-mail addresses the channel sends to; null for the others.</param>
public sealed class AlertChannelAdapter(string name, IAlertChannel channel, IReadOnlyList<string> addresses = null) : INotificationChannel
{
    /// <inheritdoc/>
    public string Name => name;

    /// <inheritdoc/>
    public IReadOnlyList<string> Addresses => addresses ?? [];

    /// <inheritdoc/>
    public Task<ChannelResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
        => channel.SendAsync(AlertType.All, new AlertPayload
        {
            Title = message.Title,
            Message = message.Body,
            Severity = message.Severity,
            Category = string.IsNullOrWhiteSpace(message.Category) ? "Notification" : message.Category,
            Source = message.Source,
            ActionLink = message.Link,
            Actions = [.. message.Actions ?? []],
            Recipients = [.. message.Recipients ?? []],
            Timestamp = message.Timestamp
        }, cancellationToken);
}
