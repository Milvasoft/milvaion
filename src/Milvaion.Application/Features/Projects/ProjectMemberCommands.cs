using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Projects;

/// <summary>
/// The members of a project.
/// </summary>
public record GetProjectMembersQuery : IQuery<List<ProjectMemberDto>>
{
    /// <summary>Project.</summary>
    public int ProjectId { get; set; }
}

/// <summary>
/// The project roles that can be given to members.
/// </summary>
public record GetProjectRoleOptionsQuery : IQuery<List<ProjectRoleOptionDto>>;

/// <summary>
/// Users matching a search, for adding members. At most 20.
/// </summary>
public record GetProjectUserOptionsQuery : IQuery<List<ProjectUserOptionDto>>
{
    /// <summary>Project the users are for.</summary>
    public int ProjectId { get; set; }

    /// <summary>Part of the user name, name or e-mail.</summary>
    public string Search { get; set; }
}

/// <summary>
/// Adds a user to a project with a project role, or changes the role of a member.
/// </summary>
public record SaveProjectMemberCommand : ICommand<int>
{
    /// <summary>Project.</summary>
    public int ProjectId { get; set; }

    /// <summary>User.</summary>
    public int UserId { get; set; }

    /// <summary>A role with the Project scope.</summary>
    public int RoleId { get; set; }
}

/// <summary>
/// Removes a member from a project.
/// </summary>
public record RemoveProjectMemberCommand : ICommand<int>
{
    /// <summary>Project.</summary>
    public int ProjectId { get; set; }

    /// <summary>User.</summary>
    public int UserId { get; set; }
}

/// <summary>
/// Handles the member list.
/// </summary>
public class GetProjectMembersQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, ProjectCaller caller, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<GetProjectMembersQuery, List<ProjectMemberDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ProjectMemberDto>>> Handle(GetProjectMembersQuery request, CancellationToken cancellationToken)
    {
        if (!caller.CanListMembers(request.ProjectId))
            httpContextAccessor.HttpContext.Response.ThrowWithForbidden();

        var members = await dbContextAccessor.GetDbContext()
                                             .Set<ProjectMembership>()
                                             .AsNoTracking()
                                             .Where(m => m.ProjectId == request.ProjectId && !m.User.IsDeleted)
                                             .OrderBy(m => m.User.UserName)
                                             .Select(m => new ProjectMemberDto
                                             {
                                                 UserId = m.UserId,
                                                 UserName = m.User.UserName,
                                                 FullName = (m.User.Name + " " + m.User.Surname).Trim(),
                                                 Email = m.User.Email,
                                                 RoleId = m.RoleId,
                                                 RoleName = m.Role.Name,
                                                 Source = m.Source
                                             })
                                             .ToListAsync(cancellationToken);

        return Response<List<ProjectMemberDto>>.Success(members);
    }
}

/// <summary>
/// Handles the role options.
/// </summary>
public class GetProjectRoleOptionsQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetProjectRoleOptionsQuery, List<ProjectRoleOptionDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ProjectRoleOptionDto>>> Handle(GetProjectRoleOptionsQuery request, CancellationToken cancellationToken)
    {
        var roles = await dbContextAccessor.GetDbContext()
                                           .Set<Role>()
                                           .AsNoTracking()
                                           .Where(r => r.Scope == RoleScope.Project && !r.IsDeleted)
                                           .OrderBy(r => r.Name)
                                           .Select(r => new ProjectRoleOptionDto { Id = r.Id, Name = r.Name, PermissionCount = r.RolePermissionRelations.Count })
                                           .ToListAsync(cancellationToken);

        return Response<List<ProjectRoleOptionDto>>.Success(roles);
    }
}

/// <summary>
/// Handles the user options.
/// </summary>
public class GetProjectUserOptionsQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, ProjectCaller caller, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<GetProjectUserOptionsQuery, List<ProjectUserOptionDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ProjectUserOptionDto>>> Handle(GetProjectUserOptionsQuery request, CancellationToken cancellationToken)
    {
        if (!caller.CanManageMembers(request.ProjectId))
            httpContextAccessor.HttpContext.Response.ThrowWithForbidden();

        var search = request.Search?.Trim().ToLower() ?? string.Empty;

        var users = await dbContextAccessor.GetDbContext()
                                           .Set<User>()
                                           .AsNoTracking()
                                           .Where(u => !u.IsDeleted && u.UserName != GlobalConstant.RootUsername)
                                           .Where(u => search == string.Empty
                                                       || u.UserName.ToLower().Contains(search)
                                                       || (u.Name + " " + u.Surname).ToLower().Contains(search)
                                                       || u.Email.ToLower().Contains(search))
                                           .OrderBy(u => u.UserName)
                                           .Take(20)
                                           .Select(u => new ProjectUserOptionDto { Id = u.Id, UserName = u.UserName, FullName = (u.Name + " " + u.Surname).Trim() })
                                           .ToListAsync(cancellationToken);

        return Response<List<ProjectUserOptionDto>>.Success(users);
    }
}

/// <summary>
/// Handles adding a member or changing a member's role.
/// </summary>
/// <remarks>
/// Only project roles can be given, and only roles whose permissions the caller holds where the request runs, so a
/// project owner cannot hand out more than they have. Memberships that come from single sign-on are replaced at every
/// sign-in, so they are changed at the identity provider instead.
/// </remarks>
[Log]
[UserActivityTrack(UserActivity.SaveProjectMember)]
public record SaveProjectMemberCommandHandler(IMilvaionRepositoryBase<ProjectMembership> MembershipRepository,
                                              IMilvaionRepositoryBase<Project> ProjectRepository,
                                              IMilvaionRepositoryBase<Role> RoleRepository,
                                              IMilvaionRepositoryBase<User> UserRepository,
                                              IPrivilegeGuard PrivilegeGuard,
                                              IProjectDirectory Directory,
                                              ProjectCaller Caller,
                                              IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<SaveProjectMemberCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(SaveProjectMemberCommand request, CancellationToken cancellationToken)
    {
        if (!Caller.CanManageMembers(request.ProjectId))
            HttpContextAccessor.HttpContext.Response.ThrowWithForbidden();

        if (!await ProjectRepository.AnyAsync(p => p.Id == request.ProjectId, cancellationToken: cancellationToken))
            return Response<int>.Error(default, "The project does not exist.");

        if (!await UserRepository.AnyAsync(u => u.Id == request.UserId && !u.IsDeleted, cancellationToken: cancellationToken))
            return Response<int>.Error(default, "The user does not exist.");

        if (!await RoleRepository.AnyAsync(r => r.Id == request.RoleId && r.Scope == RoleScope.Project && !r.IsDeleted, cancellationToken: cancellationToken))
            return Response<int>.Error(default, "Choose a role with the Project scope. Roles with the Instance scope are given to users directly.");

        await PrivilegeGuard.EnsureCanGrantRolesAsync([request.RoleId], cancellationToken);

        var membership = await MembershipRepository.GetFirstOrDefaultAsync(m => m.ProjectId == request.ProjectId && m.UserId == request.UserId, cancellationToken: cancellationToken);

        if (membership is null)
        {
            membership = new ProjectMembership { ProjectId = request.ProjectId, UserId = request.UserId, RoleId = request.RoleId, Source = ExternalProvider.Local };

            await MembershipRepository.AddAsync(membership, cancellationToken);
        }
        else
        {
            if (membership.Source != ExternalProvider.Local)
                return Response<int>.Error(default, "This membership comes from single sign-on and is replaced at every sign-in. Change the mapping of the identity provider instead.");

            // The role being taken away must be one the caller could give, or a project owner could demote an owner above them.
            await PrivilegeGuard.EnsureCanGrantRolesAsync([membership.RoleId], cancellationToken);

            membership.RoleId = request.RoleId;

            await MembershipRepository.UpdateAsync(membership, cancellationToken, m => m.RoleId);
        }

        Directory.InvalidateUser(request.UserId);

        return Response<int>.Success(membership.Id);
    }
}

/// <summary>
/// Handles removing a member.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.RemoveProjectMember)]
public record RemoveProjectMemberCommandHandler(IMilvaionRepositoryBase<ProjectMembership> MembershipRepository,
                                                IPrivilegeGuard PrivilegeGuard,
                                                IProjectDirectory Directory,
                                                ProjectCaller Caller,
                                                IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<RemoveProjectMemberCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(RemoveProjectMemberCommand request, CancellationToken cancellationToken)
    {
        if (!Caller.CanManageMembers(request.ProjectId))
            HttpContextAccessor.HttpContext.Response.ThrowWithForbidden();

        var membership = await MembershipRepository.GetFirstOrDefaultAsync(m => m.ProjectId == request.ProjectId && m.UserId == request.UserId, cancellationToken: cancellationToken);

        if (membership is null)
            return Response<int>.Error(default, "The user is not a member of the project.");

        if (membership.Source != ExternalProvider.Local)
            return Response<int>.Error(default, "This membership comes from single sign-on and is replaced at every sign-in. Change the mapping of the identity provider instead.");

        await PrivilegeGuard.EnsureCanGrantRolesAsync([membership.RoleId], cancellationToken);

        await MembershipRepository.DeleteAsync(membership, cancellationToken: cancellationToken);

        Directory.InvalidateUser(request.UserId);

        return Response<int>.Success(membership.Id);
    }
}
