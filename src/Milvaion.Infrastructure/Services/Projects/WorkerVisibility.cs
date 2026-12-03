using Milvaion.Application.Interfaces;
using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.Infrastructure.Services.Projects;

/// <summary>
/// Which workers the current code may see and remove. Shared by the Redis and PostgreSQL worker stores.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>System scopes (background services) see every worker.</item>
/// <item>A request sees the workers that can run its project's jobs: gateway workers of that project, and every worker
/// that takes its jobs from the broker. A request whose project is unresolved sees none.</item>
/// <item>A request may remove a gateway worker of its own project. A broker worker serves every project, so it is
/// removed from the Default project only.</item>
/// </list>
/// </remarks>
public static class WorkerVisibility
{
    /// <summary>
    /// True when nothing has to be checked: no project context, or a system scope.
    /// </summary>
    public static bool SeesAll(IProjectContext projectContext) => projectContext is null || projectContext.Kind == ProjectScopeKind.System;

    /// <summary>
    /// The workers of <paramref name="workers"/> the current code may see.
    /// </summary>
    public static async Task<List<CachedWorker>> FilterAsync(List<CachedWorker> workers, IProjectContext projectContext, IWorkerProjectDirectory directory, CancellationToken cancellationToken)
    {
        if (SeesAll(projectContext) || workers is null)
            return workers ?? [];

        if (projectContext.Kind != ProjectScopeKind.Resolved)
            return [];

        var gatewayProjects = directory is null ? new Dictionary<string, int>() : await directory.GetGatewayProjectsAsync(cancellationToken);

        return [.. workers.Where(w => WorkerProjects.Serves(gatewayProjects, w.WorkerId, projectContext.ProjectId))];
    }

    /// <summary>
    /// True when the current code may see <paramref name="workerId"/>.
    /// </summary>
    public static async Task<bool> CanSeeAsync(string workerId, IProjectContext projectContext, IWorkerProjectDirectory directory, CancellationToken cancellationToken)
    {
        if (SeesAll(projectContext))
            return true;

        if (projectContext.Kind != ProjectScopeKind.Resolved)
            return false;

        var gatewayProjects = directory is null ? new Dictionary<string, int>() : await directory.GetGatewayProjectsAsync(cancellationToken);

        return WorkerProjects.Serves(gatewayProjects, workerId, projectContext.ProjectId);
    }

    /// <summary>
    /// True when the current code may remove <paramref name="workerId"/>.
    /// </summary>
    public static async Task<bool> CanRemoveAsync(string workerId, IProjectContext projectContext, IWorkerProjectDirectory directory, CancellationToken cancellationToken)
    {
        if (SeesAll(projectContext))
            return true;

        if (projectContext.Kind != ProjectScopeKind.Resolved)
            return false;

        var gatewayProjects = directory is null ? new Dictionary<string, int>() : await directory.GetGatewayProjectsAsync(cancellationToken);

        return WorkerProjects.ProjectOf(gatewayProjects, workerId) is { } bound
            ? bound == projectContext.ProjectId
            : projectContext.CanSeeDefaultProjectResources;
    }
}
