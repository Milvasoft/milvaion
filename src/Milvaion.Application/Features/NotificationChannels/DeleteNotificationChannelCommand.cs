using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Deletes a channel. Alert rules that still name it skip it.
/// </summary>
public record DeleteNotificationChannelCommand : ICommand<Guid>
{
    /// <summary>Id of the channel.</summary>
    public Guid ChannelId { get; set; }
}

/// <summary>
/// Handles channel deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteNotificationChannel)]
public record DeleteNotificationChannelCommandHandler(IMilvaionRepositoryBase<NotificationChannel> ChannelRepository,
                                                      NotificationChannelAccess Access,
                                                      INotificationChannelRegistry Registry,
                                                      IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<DeleteNotificationChannelCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteNotificationChannelCommand request, CancellationToken cancellationToken)
    {
        using var scope = Access.EnterScope();

        var channel = await ChannelRepository.GetByIdAsync(request.ChannelId, cancellationToken: cancellationToken);

        if (channel is null || !Access.Allows(channel.ProjectId))
            return Response<Guid>.Error(request.ChannelId, Localizer[MessageKey.NotificationChannelNotFound]);

        await ChannelRepository.DeleteAsync(channel, cancellationToken: cancellationToken);

        await Registry.InvalidateAsync(cancellationToken);

        return Response<Guid>.Success(request.ChannelId);
    }
}
