using Microsoft.AspNetCore.Http;
using Milvaion.Application.GitSync;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Security.Claims;

namespace Milvaion.Application.Features.GitSync;

/// <summary>
/// The Git connection of the current project; null data when it has none.
/// </summary>
public record GetGitSyncConnectionQuery : IQuery<GitSyncConnectionDto>;

/// <summary>
/// Creates or updates the Git connection of the current project.
/// </summary>
public class SaveGitSyncConnectionCommand : GitSyncConnectionDto, ICommand<GitSyncConnectionDto>
{
}

/// <summary>
/// Removes the Git connection of the current project. The repository stays as it is.
/// </summary>
public record DeleteGitSyncConnectionCommand : ICommand<bool>;

/// <summary>
/// Reads the branch and plans what a pull would do. Changes nothing.
/// </summary>
public record PlanGitPullCommand : ICommand<GitSyncPlan>;

/// <summary>
/// Applies a pull.
/// </summary>
public record ApplyGitPullCommand : ICommand<GitPullResult>
{
    /// <summary>The commit the reviewed plan was made from. When the branch moved since, nothing is applied.</summary>
    public string Commit { get; set; }

    /// <summary>The items to apply. Empty applies those the plan selected; conflicts under the Manual policy are applied only when listed.</summary>
    public List<string> Keys { get; set; } = [];
}

/// <summary>
/// Writes the project's jobs, workflows and calendars to the branch and pushes them.
/// </summary>
public record PushToGitCommand : ICommand<GitPushResult>
{
    /// <summary>Commit message.</summary>
    public string Message { get; set; }

    /// <summary>Overwrites changes made in the repository since the last sync.</summary>
    public bool Force { get; set; }
}

internal static class GitSyncCaller
{
    public static string Name(IHttpContextAccessor accessor) => accessor?.HttpContext?.User?.Identity?.Name ?? GlobalConstant.SystemUsername;

    public static string Email(IHttpContextAccessor accessor)
    {
        var user = accessor?.HttpContext?.User;

        return user?.FindFirstValue(ClaimTypes.Email) ?? user?.FindFirstValue("email");
    }

    public static bool TryProject(IProjectContext context, out int projectId)
    {
        projectId = context?.Kind == ProjectScopeKind.Resolved ? context.ProjectId : 0;

        return projectId > 0;
    }

    public const string NoProject = "Select a project first.";
}

/// <summary>Handles <see cref="GetGitSyncConnectionQuery"/>.</summary>
public record GetGitSyncConnectionQueryHandler(IGitSyncService Service, IProjectContext ProjectContext) : IInterceptable, IQueryHandler<GetGitSyncConnectionQuery, GitSyncConnectionDto>
{
    /// <inheritdoc/>
    public async Task<Response<GitSyncConnectionDto>> Handle(GetGitSyncConnectionQuery request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<GitSyncConnectionDto>.Error(null, GitSyncCaller.NoProject);

        return Response<GitSyncConnectionDto>.Success(GitSyncConnectionDto.From(await Service.GetConnectionAsync(projectId, cancellationToken)));
    }
}

/// <summary>Handles <see cref="SaveGitSyncConnectionCommand"/>.</summary>
[UserActivityTrack(UserActivity.SaveGitSyncConnection, RecordRequest = false)]
public record SaveGitSyncConnectionCommandHandler(IGitSyncService Service, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<SaveGitSyncConnectionCommand, GitSyncConnectionDto>
{
    /// <inheritdoc/>
    public async Task<Response<GitSyncConnectionDto>> Handle(SaveGitSyncConnectionCommand request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<GitSyncConnectionDto>.Error(null, GitSyncCaller.NoProject);

        try
        {
            return Response<GitSyncConnectionDto>.Success(GitSyncConnectionDto.From(await Service.SaveConnectionAsync(projectId, request, cancellationToken)));
        }
        catch (ArgumentException ex)
        {
            return Response<GitSyncConnectionDto>.Error(null, ex.Message);
        }
    }
}

/// <summary>Handles <see cref="DeleteGitSyncConnectionCommand"/>.</summary>
[UserActivityTrack(UserActivity.DeleteGitSyncConnection)]
public record DeleteGitSyncConnectionCommandHandler(IGitSyncService Service, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<DeleteGitSyncConnectionCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(DeleteGitSyncConnectionCommand request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<bool>.Error(false, GitSyncCaller.NoProject);

        return Response<bool>.Success(await Service.DeleteConnectionAsync(projectId, cancellationToken));
    }
}

/// <summary>Handles <see cref="PlanGitPullCommand"/>.</summary>
public record PlanGitPullCommandHandler(IGitSyncService Service, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<PlanGitPullCommand, GitSyncPlan>
{
    /// <inheritdoc/>
    public async Task<Response<GitSyncPlan>> Handle(PlanGitPullCommand request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<GitSyncPlan>.Error(null, GitSyncCaller.NoProject);

        try
        {
            return Response<GitSyncPlan>.Success(await Service.PlanPullAsync(projectId, cancellationToken));
        }
        catch (GitOperationException ex)
        {
            return Response<GitSyncPlan>.Error(null, ex.Message);
        }
    }
}

/// <summary>Handles <see cref="ApplyGitPullCommand"/>.</summary>
[UserActivityTrack(UserActivity.PullFromGit)]
public record ApplyGitPullCommandHandler(IGitSyncService Service, IProjectContext ProjectContext, IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<ApplyGitPullCommand, GitPullResult>
{
    /// <inheritdoc/>
    public async Task<Response<GitPullResult>> Handle(ApplyGitPullCommand request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<GitPullResult>.Error(null, GitSyncCaller.NoProject);

        try
        {
            var result = await Service.PullAsync(projectId, request.Commit, request.Keys ?? [], GitSyncCaller.Name(HttpContextAccessor), cancellationToken);

            return result.Failed.Count > 0
                ? Response<GitPullResult>.Error(result, $"{result.Failed.Count} item(s) could not be applied.")
                : Response<GitPullResult>.Success(result);
        }
        catch (GitOperationException ex)
        {
            return Response<GitPullResult>.Error(null, ex.Message);
        }
    }
}

/// <summary>Handles <see cref="PushToGitCommand"/>.</summary>
[UserActivityTrack(UserActivity.PushToGit)]
public record PushToGitCommandHandler(IGitSyncService Service, IProjectContext ProjectContext, IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<PushToGitCommand, GitPushResult>
{
    /// <inheritdoc/>
    public async Task<Response<GitPushResult>> Handle(PushToGitCommand request, CancellationToken cancellationToken)
    {
        if (!GitSyncCaller.TryProject(ProjectContext, out var projectId))
            return Response<GitPushResult>.Error(null, GitSyncCaller.NoProject);

        if (request.Message?.Length > 2000)
            return Response<GitPushResult>.Error(null, "The commit message is longer than 2000 characters.");

        try
        {
            var result = await Service.PushAsync(projectId, request.Message, request.Force, GitSyncCaller.Name(HttpContextAccessor), GitSyncCaller.Email(HttpContextAccessor), cancellationToken);

            return result.Blocked.Count > 0
                ? Response<GitPushResult>.Error(result, $"RepositoryChanged: The repository has {result.Blocked.Count} change(s) since the last sync. Pull them first, or push with force to overwrite them.")
                : Response<GitPushResult>.Success(result);
        }
        catch (GitOperationException ex)
        {
            return Response<GitPushResult>.Error(null, ex.Message);
        }
    }
}
