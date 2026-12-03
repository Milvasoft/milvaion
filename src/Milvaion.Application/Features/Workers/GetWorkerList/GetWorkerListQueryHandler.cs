using Mapster;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.WorkerDtos;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Workers.GetWorkerList;

/// <summary>
/// Handles the worker list: the workers that can run the jobs of the request's project, or every worker with the
/// project it serves for an instance-wide caller.
/// </summary>
public class GetWorkerListQueryHandler(IWorkerStore workerStore,
                                       IProjectContext projectContext = null,
                                       IWorkerProjectDirectory workerProjects = null,
                                       IMilvaionDbContextAccessor dbContextAccessor = null,
                                       IHttpContextAccessor httpContextAccessor = null) : IInterceptable, IQueryHandler<GetWorkerListQuery, List<WorkerDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<WorkerDto>>> Handle(GetWorkerListQuery request, CancellationToken cancellationToken)
    {
        var user = httpContextAccessor?.HttpContext?.User;
        var allProjects = request.AllProjects
                          && (user?.IsInRole(PermissionCatalog.App.SuperAdmin) == true || user?.IsInRole(PermissionCatalog.WorkerAdministration.List) == true);

        List<Milvasoft.Milvaion.Sdk.Models.CachedWorker> workers;

        using (allProjects ? projectContext?.EnterSystemScope() : null)
            workers = await workerStore.GetAllWorkersAsync(cancellationToken);

        var workerDtos = workers.Adapt<List<WorkerDto>>();

        await WorkerProjectInfo.AddAsync(workerDtos, workerProjects, dbContextAccessor, cancellationToken);

        return new ListResponse<WorkerDto>
        {
            Data = workerDtos,
            TotalDataCount = workerDtos.Count
        };
    }
}

/// <summary>
/// Fills in how a worker connects and the project it serves.
/// </summary>
public static class WorkerProjectInfo
{
    /// <summary>
    /// Sets <see cref="WorkerDto.ConnectsThrough"/> and the project fields of each worker.
    /// </summary>
    public static async Task AddAsync(IReadOnlyCollection<WorkerDto> workers, IWorkerProjectDirectory workerProjects, IMilvaionDbContextAccessor dbContextAccessor, CancellationToken cancellationToken)
    {
        if (workers.Count == 0)
            return;

        var gatewayProjects = workerProjects is null ? new Dictionary<string, int>() : await workerProjects.GetGatewayProjectsAsync(cancellationToken);

        var ids = workers.Select(w => WorkerProjects.ProjectOf(gatewayProjects, w.WorkerId)).OfType<int>().Distinct().ToList();

        var projects = ids.Count == 0 || dbContextAccessor is null
            ? []
            : await dbContextAccessor.GetDbContext().Set<Project>().AsNoTracking()
                                     .Where(p => ids.Contains(p.Id))
                                     .Select(p => new { p.Id, p.Slug, p.Name })
                                     .ToDictionaryAsync(p => p.Id, cancellationToken);

        foreach (var worker in workers)
        {
            var projectId = WorkerProjects.ProjectOf(gatewayProjects, worker.WorkerId);

            worker.ConnectsThrough = projectId is null ? "Broker" : "Gateway";
            worker.ProjectId = projectId;

            if (projectId is { } id && projects.TryGetValue(id, out var project))
            {
                worker.ProjectSlug = project.Slug;
                worker.ProjectName = project.Name;
            }
        }
    }
}
