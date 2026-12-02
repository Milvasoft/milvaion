using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Lists the channels added in the panel. Secrets are never returned.
/// </summary>
public record GetNotificationChannelListQuery : IQuery<NotificationChannelListDto>;

/// <summary>
/// Handles <see cref="GetNotificationChannelListQuery"/>.
/// </summary>
public class GetNotificationChannelListQueryHandler(INotificationChannelRegistry registry, ISecretCipher cipher, IMilvaionRepositoryBase<Project> projectRepository) : IInterceptable, IQueryHandler<GetNotificationChannelListQuery, NotificationChannelListDto>
{
    /// <inheritdoc/>
    public async Task<Response<NotificationChannelListDto>> Handle(GetNotificationChannelListQuery request, CancellationToken cancellationToken)
    {
        var channels = await registry.GetAllAsync(cancellationToken);

        var projects = await projectRepository.GetAllAsync(projection: p => new Project { Id = p.Id, Name = p.Name }, cancellationToken: cancellationToken);

        return Response<NotificationChannelListDto>.Success(new NotificationChannelListDto
        {
            EncryptionConfigured = cipher.IsConfigured,
            Channels = [.. channels.Select(NotificationChannelDto.From)],
            Projects = [.. projects.OrderBy(p => p.Name).Select(p => new NotificationChannelProjectDto(p.Id, p.Name))]
        });
    }
}
