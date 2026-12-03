using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Projects;

/// <summary>
/// Lists every project, for the projects page.
/// </summary>
public record GetProjectListQuery : IQuery<List<ProjectDto>>
{
    /// <summary>Also count what each project holds (jobs, workflows, secrets, keys). Executions and runs are not counted here.</summary>
    public bool IncludeUsage { get; set; } = true;
}

/// <summary>
/// One project with what it holds, executions and runs included.
/// </summary>
public record GetProjectDetailQuery : IQuery<ProjectDto>
{
    /// <summary>Id.</summary>
    public int Id { get; set; }
}

/// <summary>
/// The projects the caller can work in, with the caller's permissions in each. Needs no permission.
/// </summary>
public record GetMyProjectsQuery : IQuery<MyProjectsDto>;

/// <summary>
/// Handles the project list.
/// </summary>
public class GetProjectListQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, IProjectAdministration administration) : IInterceptable, IQueryHandler<GetProjectListQuery, List<ProjectDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ProjectDto>>> Handle(GetProjectListQuery request, CancellationToken cancellationToken)
    {
        var projects = await ProjectReads.ListAsync(dbContextAccessor, null, cancellationToken);

        if (request.IncludeUsage && projects.Count > 0)
        {
            var usage = await administration.GetUsageAsync([.. projects.Select(p => p.Id)], countHistory: false, cancellationToken);

            foreach (var project in projects)
                project.Usage = usage.GetValueOrDefault(project.Id);
        }

        return Response<List<ProjectDto>>.Success(projects);
    }
}

/// <summary>
/// Handles the project detail.
/// </summary>
public class GetProjectDetailQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, IProjectAdministration administration) : IInterceptable, IQueryHandler<GetProjectDetailQuery, ProjectDto>
{
    /// <inheritdoc/>
    public async Task<Response<ProjectDto>> Handle(GetProjectDetailQuery request, CancellationToken cancellationToken)
    {
        var project = (await ProjectReads.ListAsync(dbContextAccessor, request.Id, cancellationToken)).FirstOrDefault();

        if (project is null)
            return Response<ProjectDto>.Error(null, "The project does not exist.");

        project.Usage = (await administration.GetUsageAsync([project.Id], countHistory: true, cancellationToken)).GetValueOrDefault(project.Id);

        return Response<ProjectDto>.Success(project);
    }
}

/// <summary>
/// Handles the caller's projects.
/// </summary>
/// <remarks>
/// The permissions in each project follow the request resolution: super admins hold everything everywhere; in the
/// Default project a user holds the permissions of their roles and of a Default membership; in any other project the
/// instance permissions of their roles and the permissions of the membership's project role.
/// </remarks>
public class GetMyProjectsQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, IProjectsFeature feature, IProjectContext projectContext, ProjectCaller caller) : IInterceptable, IQueryHandler<GetMyProjectsQuery, MyProjectsDto>
{
    /// <inheritdoc/>
    public async Task<Response<MyProjectsDto>> Handle(GetMyProjectsQuery request, CancellationToken cancellationToken)
    {
        var dbContext = dbContextAccessor.GetDbContext();
        var enabled = feature.Enabled;

        var result = new MyProjectsDto
        {
            Enabled = enabled,
            Source = feature.Source,
            IsSuperAdmin = caller.IsSuperAdmin,
            CurrentSlug = projectContext.Kind == ProjectScopeKind.Resolved && projectContext.ProjectSlug != null ? projectContext.ProjectSlug : ProjectDefaults.DefaultProjectSlug
        };

        var projects = await dbContext.Set<Project>().AsNoTracking()
                                      .Where(p => enabled || p.Id == ProjectDefaults.DefaultProjectId)
                                      .OrderByDescending(p => p.Id == ProjectDefaults.DefaultProjectId)
                                      .ThenBy(p => p.Name)
                                      .Select(p => new MyProjectDto { Id = p.Id, Slug = p.Slug, Name = p.Name, Color = p.Color, IsDefault = p.Id == ProjectDefaults.DefaultProjectId, IsArchived = p.ArchivedAt != null })
                                      .ToListAsync(cancellationToken);

        if (caller.IsSuperAdmin)
        {
            foreach (var project in projects)
                project.Permissions = [PermissionCatalog.App.SuperAdmin];

            result.Projects = projects;

            return Response<MyProjectsDto>.Success(result);
        }

        var userId = await caller.GetUserIdAsync(cancellationToken);

        if (userId is null)
        {
            // An api key works in its own project only, with its own permissions.
            result.Projects = [.. projects.Where(p => p.Slug == result.CurrentSlug)];

            foreach (var project in result.Projects)
                project.Permissions = [.. caller.Permissions];

            return Response<MyProjectsDto>.Success(result);
        }

        var rolePermissions = await dbContext.Set<UserRoleRelation>().AsNoTracking()
                                             .Where(r => r.UserId == userId && !r.Role.IsDeleted)
                                             .SelectMany(r => r.Role.RolePermissionRelations.Select(rp => rp.Permission.PermissionGroup + "." + rp.Permission.Name))
                                             .Distinct()
                                             .ToListAsync(cancellationToken);

        var memberships = await dbContext.Set<ProjectMembership>().AsNoTracking()
                                         .Where(m => m.UserId == userId)
                                         .Select(m => new
                                         {
                                             m.ProjectId,
                                             RoleName = m.Role.Name,
                                             Permissions = m.Role.Scope == RoleScope.Project && !m.Role.IsDeleted
                                                 ? m.Role.RolePermissionRelations.Select(rp => rp.Permission.PermissionGroup + "." + rp.Permission.Name).ToList()
                                                 : new List<string>()
                                         })
                                         .ToListAsync(cancellationToken);

        var instancePermissions = rolePermissions.Where(p => !PermissionScopes.IsProjectPermission(p)).ToList();

        foreach (var project in projects)
        {
            var membership = memberships.FirstOrDefault(m => m.ProjectId == project.Id);

            if (!project.IsDefault && membership is null)
                continue;

            // While projects are off the request runs as before projects existed: the roles decide.
            var basePermissions = project.IsDefault || !enabled ? rolePermissions : instancePermissions;

            project.Role = membership?.RoleName;
            project.Permissions = [.. basePermissions.Concat(membership?.Permissions ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

            result.Projects.Add(project);
        }

        return Response<MyProjectsDto>.Success(result);
    }
}

/// <summary>
/// Project reads shared by the list and the detail.
/// </summary>
internal static class ProjectReads
{
    public static Task<List<ProjectDto>> ListAsync(IMilvaionDbContextAccessor accessor, int? id, CancellationToken cancellationToken)
        => accessor.GetDbContext()
                   .Set<Project>()
                   .AsNoTracking()
                   .Where(p => id == null || p.Id == id)
                   .OrderByDescending(p => p.Id == ProjectDefaults.DefaultProjectId)
                   .ThenBy(p => p.ArchivedAt != null)
                   .ThenBy(p => p.Name)
                   .Select(p => new ProjectDto
                   {
                       Id = p.Id,
                       Slug = p.Slug,
                       Name = p.Name,
                       Description = p.Description,
                       Color = p.Color,
                       IsDefault = p.Id == ProjectDefaults.DefaultProjectId,
                       ArchivedAt = p.ArchivedAt,
                       CreationDate = p.CreationDate ?? DateTime.MinValue,
                       MemberCount = p.Memberships.Count
                   })
                   .ToListAsync(cancellationToken);
}
