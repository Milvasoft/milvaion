using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Lists the channels added in the panel that the caller may manage. Secrets are never returned.
/// </summary>
public record GetNotificationChannelListQuery : IQuery<NotificationChannelListDto>;

/// <summary>
/// Handles <see cref="GetNotificationChannelListQuery"/>.
/// </summary>
public class GetNotificationChannelListQueryHandler(INotificationChannelRegistry registry, ISecretCipher cipher, IMilvaionRepositoryBase<Project> projectRepository, NotificationChannelAccess access) : IInterceptable, IQueryHandler<GetNotificationChannelListQuery, NotificationChannelListDto>
{
    /// <inheritdoc/>
    public async Task<Response<NotificationChannelListDto>> Handle(GetNotificationChannelListQuery request, CancellationToken cancellationToken)
    {
        var channels = await registry.GetAllAsync(cancellationToken);

        var seesAll = access.IsSuperAdmin;
        var ownProjectId = access.ProjectId;
        var projects = await projectRepository.GetAllAsync(condition: p => seesAll || p.Id == ownProjectId, projection: p => new Project { Id = p.Id, Name = p.Name }, cancellationToken: cancellationToken);

        return Response<NotificationChannelListDto>.Success(new NotificationChannelListDto
        {
            EncryptionConfigured = cipher.IsConfigured,
            CanManageAllProjects = access.IsSuperAdmin,
            Channels = [.. channels.Where(c => access.Allows(c.ProjectId)).Select(NotificationChannelDto.From)],
            Projects = [.. projects.OrderBy(p => p.Name).Select(p => new NotificationChannelProjectDto(p.Id, p.Name))]
        });
    }
}
