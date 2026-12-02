using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Sends a fixed test message through a saved channel, enabled or not.
/// </summary>
public record TestNotificationChannelCommand : ICommand<NotificationChannelTestResultDto>
{
    /// <summary>Id of the channel.</summary>
    public Guid ChannelId { get; set; }
}

/// <summary>
/// Handles the test.
/// </summary>
/// <remarks>
/// The result tells only whether it worked. Why it failed, and what the other side answered, would make the test a way to
/// probe other addresses.
/// </remarks>
[Log]
[UserActivityTrack(UserActivity.TestNotificationChannel)]
public record TestNotificationChannelCommandHandler(INotificationChannelRegistry Registry, NotificationChannelAccess Access, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<TestNotificationChannelCommand, NotificationChannelTestResultDto>
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(15);

    /// <inheritdoc/>
    public async Task<Response<NotificationChannelTestResultDto>> Handle(TestNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        var channel = (await Registry.GetAllAsync(cancellationToken)).FirstOrDefault(c => c.Id == request.ChannelId && Access.Allows(c.ProjectId));

        if (channel is null)
            return Response<NotificationChannelTestResultDto>.Error(null, Localizer[MessageKey.NotificationChannelNotFound]);

        var outcome = "SettingsUnreadable";

        if (channel.Channel is not null)
            outcome = await SendAsync(channel.Channel, cancellationToken) ? "Sent" : "Failed";

        return Response<NotificationChannelTestResultDto>.Success(new NotificationChannelTestResultDto
        {
            Success = outcome == "Sent",
            Outcome = outcome,
            Message = Localizer[$"NotificationChannelTest.{outcome}"]
        });
    }

    private static async Task<bool> SendAsync(INotificationChannel channel, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        try
        {
            var result = await channel.SendAsync(new NotificationMessage
            {
                Title = "Milvaion test message",
                Body = "This channel works.",
                Severity = AlertSeverity.Info,
                Category = "Test",
                Source = "Milvaion"
            }, timeout.Token).WaitAsync(timeout.Token);

            // A skipped send counts as a success for alerts, but nothing was delivered.
            return result.Success && result.Message?.StartsWith("Skipped", StringComparison.Ordinal) != true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}
