using Milvaion.Application.Dtos.WorkerDtos;
using Milvasoft.Components.CQRS.Query;

namespace Milvaion.Application.Features.Workers.GetWorkerList;

/// <summary>
/// Data transfer object for scheduledjob list.
/// </summary>
public record GetWorkerListQuery : IQuery<List<WorkerDto>>
{
    /// <summary>
    /// Every worker of every project, with the project each one serves. Needs a super admin or
    /// <c>WorkerAdministration.List</c>; without it the workers of the request's project are listed.
    /// </summary>
    public bool AllProjects { get; set; }
}