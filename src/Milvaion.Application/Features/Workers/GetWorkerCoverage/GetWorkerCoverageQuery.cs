using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Workers.GetWorkerCoverage;

/// <summary>
/// Which workers the jobs of the request's project name, and which of them no worker of the project serves. A job on
/// such a worker is queued and never picked up.
/// </summary>
public record GetWorkerCoverageQuery : IQuery<WorkerCoverageDto>;

/// <summary>
/// The workers the jobs of a project need.
/// </summary>
public class WorkerCoverageDto
{
    /// <summary>Worker ids that a worker of the project serves.</summary>
    public List<string> Served { get; set; } = [];

    /// <summary>Worker ids the project's jobs name that no worker of the project serves.</summary>
    public List<UnservedWorkerDto> Unserved { get; set; } = [];
}

/// <summary>
/// A worker id the project's jobs name that nothing in the project serves.
/// </summary>
public class UnservedWorkerDto
{
    /// <summary>Worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// <c>GatewayOfAnotherProject</c>: it is registered through the worker gateway with a key of another project.
    /// <c>NotRegistered</c>: no worker with this id is registered at all.
    /// </summary>
    public string Reason { get; set; }

    /// <summary>The project of the gateway key it is registered with, for <c>GatewayOfAnotherProject</c>.</summary>
    public string ProjectSlug { get; set; }

    /// <summary>Name of that project.</summary>
    public string ProjectName { get; set; }

    /// <summary>Jobs of the project that use it.</summary>
    public int Jobs { get; set; }
}

/// <summary>
/// Handles the coverage.
/// </summary>
public class GetWorkerCoverageQueryHandler(IWorkerStore workerStore,
                                           IMilvaionDbContextAccessor dbContextAccessor,
                                           IProjectContext projectContext,
                                           IWorkerProjectDirectory workerProjects) : IInterceptable, IQueryHandler<GetWorkerCoverageQuery, WorkerCoverageDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkerCoverageDto>> Handle(GetWorkerCoverageQuery request, CancellationToken cancellationToken)
    {
        var dbContext = dbContextAccessor.GetDbContext();

        // The jobs of the request's project, named explicitly: while projects are off the filter may be bypassed.
        var requestProjectId = projectContext.Kind == ProjectScopeKind.Resolved ? projectContext.ProjectId : ProjectDefaults.DefaultProjectId;

        var needed = await dbContext.Set<ScheduledJob>().AsNoTracking()
                                    .Where(j => j.ProjectId == requestProjectId && j.WorkerId != null && j.WorkerId != "" && !j.IsExternal)
                                    .GroupBy(j => j.WorkerId)
                                    .Select(g => new { WorkerId = g.Key, Jobs = g.Count() })
                                    .ToListAsync(cancellationToken);

        var visible = (await workerStore.GetAllWorkersAsync(cancellationToken)).Select(w => w.WorkerId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        HashSet<string> registered;

        using (projectContext.EnterSystemScope())
            registered = (await workerStore.GetAllWorkersAsync(cancellationToken)).Select(w => w.WorkerId).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var gatewayProjects = await workerProjects.GetGatewayProjectsAsync(cancellationToken);

        var result = new WorkerCoverageDto();
        var missing = new List<(UnservedWorkerDto Item, int? ProjectId)>();

        foreach (var worker in needed)
        {
            if (visible.Contains(worker.WorkerId))
            {
                result.Served.Add(worker.WorkerId);
                continue;
            }

            var projectId = registered.Contains(worker.WorkerId) ? WorkerProjects.ProjectOf(gatewayProjects, worker.WorkerId) : null;

            missing.Add((new UnservedWorkerDto
            {
                WorkerId = worker.WorkerId,
                Jobs = worker.Jobs,
                Reason = projectId is null ? "NotRegistered" : "GatewayOfAnotherProject"
            }, projectId));
        }

        var projectIds = missing.Select(m => m.ProjectId).OfType<int>().Distinct().ToList();

        var projects = projectIds.Count == 0
            ? []
            : await dbContext.Set<Project>().AsNoTracking().Where(p => projectIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, p => new { p.Slug, p.Name }, cancellationToken);

        foreach (var (item, projectId) in missing)
        {
            if (projectId is { } id && projects.TryGetValue(id, out var project))
                (item.ProjectSlug, item.ProjectName) = (project.Slug, project.Name);
        }

        result.Unserved = [.. missing.Select(m => m.Item).OrderBy(m => m.WorkerId, StringComparer.OrdinalIgnoreCase)];

        return Response<WorkerCoverageDto>.Success(result);
    }
}
