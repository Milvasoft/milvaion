using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Milvaion.Application.Features.ScheduledJobs.GetScheduledJobList;

/// <summary>
/// Data transfer object for scheduledjob list.
/// </summary>
public record GetScheduledJobListQuery : ListRequest, IListRequestQuery<ScheduledJobListDto>
{
    /// <summary>
    /// Words to look for in the name, description, tags, job type and external id of a job. Every word must match
    /// somewhere, in any order. A job id finds that job.
    /// </summary>
    public string SearchTerm { get; set; }

    /// <summary>
    /// Only jobs whose most recent execution has this status. Jobs that never ran are left out.
    /// </summary>
    public JobOccurrenceStatus? LastStatus { get; set; }
}