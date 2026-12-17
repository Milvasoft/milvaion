using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Fulow.Application.Dtos.FailedOccurrenceDtos;
using Fulow.Application.Dtos.ScheduledJobDtos;
using Fulow.Application.Dtos.UpcomingExecutionDtos;
using Fulow.Application.Features.FailedOccurrences.DeleteFailedOccurrence;
using Fulow.Application.Features.FailedOccurrences.GetFailedOccurrenceDetail;
using Fulow.Application.Features.FailedOccurrences.GetFailedOccurrenceList;
using Fulow.Application.Features.FailedOccurrences.UpdateFailedOccurrence;
using Fulow.Application.Features.ScheduledJobs.CancelJobOccurrence;
using Fulow.Application.Features.ScheduledJobs.CreateScheduledJob;
using Fulow.Application.Features.ScheduledJobs.DeleteJobOccurrence;
using Fulow.Application.Features.ScheduledJobs.DeleteScheduledJob;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurenceDetail;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurenceList;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurenceListCursor;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurrenceLogList;
using Fulow.Application.Features.ScheduledJobs.GetJobOccurrenceLogSummary;
using Fulow.Application.Features.ScheduledJobs.GetScheduledJobDetail;
using Fulow.Application.Features.ScheduledJobs.SetScheduledJobsActive;
using Fulow.Application.Features.ScheduledJobs.GetScheduledJobList;
using Fulow.Application.Features.ScheduledJobs.GetTagList;
using Fulow.Application.Features.ScheduledJobs.GetUpcomingExecutionList;
using Fulow.Application.Features.ScheduledJobs.TriggerScheduledJob;
using Fulow.Application.Features.ScheduledJobs.UpdateScheduledJob;
using Fulow.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Fulow.Api.Controllers;

/// <summary>
/// ScheduledJob endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class JobsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Gets jobs.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.List)]
    [HttpPatch]
    public Task<ListResponse<ScheduledJobListDto>> GetScheduledJobsAsync(GetScheduledJobListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Get job according to job id.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("job")]
    public Task<Response<ScheduledJobDetailDto>> GetScheduledJobAsync([FromQuery] GetScheduledJobDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Adds job.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Create)]
    [HttpPost("job")]
    public Task<Response<Guid>> AddScheduledJobAsync(CreateScheduledJobCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Updates job. Only the fields that are sent as isUpdated true are updated.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Update)]
    [HttpPut("job")]
    public Task<Response<Guid>> UpdateScheduledJobAsync(UpdateScheduledJobCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Removes job.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Delete)]
    [HttpDelete("job")]
    public Task<Response<Guid>> RemoveScheduledJobAsync([FromQuery] DeleteScheduledJobCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Manually triggers a scheduled job (creates occurrence and executes immediately).
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Trigger)]
    [HttpPost("job/trigger")]
    public Task<Response<Guid>> TriggerJobAsync(TriggerScheduledJobCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Switches many jobs on or off at once: the selected ones (jobIds), the ones with a tag, the ones of a worker, or all
    /// jobs of the current project. External jobs are left alone. Recorded once in the activity log.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns>How many jobs matched, changed, and were skipped as external.</returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.BulkSetActive)]
    [HttpPut("active")]
    public Task<Response<SetScheduledJobsActiveResult>> SetJobsActiveAsync(SetScheduledJobsActiveCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets job occurrences.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.List)]
    [HttpPatch("occurrences/list")]
    public Task<ListResponse<JobOccurrenceListDto>> GetJobOccurrencesAsync(GetJobOccurrenceListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets job occurrences.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.List)]
    [HttpPatch("occurrences")]
    public async Task<CursorListResponse<JobOccurrenceListDto>> GetJobOccurrencesCursorAsync(GetJobOccurenceListCursorQuery request, CancellationToken cancellation) => (await _mediator.Send(request, cancellation)).Data;

    /// <summary>
    /// Gets job occurrence detail.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("occurrences/occurrence")]
    public Task<Response<JobOccurrenceDetailDto>> GetJobOccurrenceDetailAsync([FromQuery] GetJobOccurrenceDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Cancels a running job occurrence.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Cancel)]
    [HttpPost("occurrences/cancel")]
    public Task<Response<bool>> CancelJobOccurrenceAsync(CancelJobOccurrenceCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a job occurrence (only completed/failed/cancelled occurrences can be deleted).
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Delete)]
    [HttpDelete("occurrences/occurrence")]
    public Task<Response<List<Guid>>> DeleteJobOccurrenceAsync([FromBody] DeleteJobOccurrenceCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets job tags.
    /// </summary>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("tags")]
    public Task<Response<List<string>>> GetTagsAsync(CancellationToken cancellation) => _mediator.Send(new GetTagListQuery(), cancellation);

    /// <summary>
    /// Gets the runs that are coming up next, for both jobs and workflows.
    /// </summary>
    /// <remarks>
    /// Read-only and derived from the live schedule, so it reuses the job list permission
    /// rather than introducing one that would need a migration to seed.
    /// </remarks>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.List)]
    [HttpGet("upcoming")]
    public Task<Response<UpcomingExecutionListDto>> GetUpcomingExecutionsAsync([FromQuery] GetUpcomingExecutionListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Searches worker execution log lines across every job.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("logs")]
    public Task<Response<JobOccurrenceLogSearchDto>> SearchJobOccurrenceLogsAsync([FromQuery] GetJobOccurrenceLogListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Aggregates worker execution logs over a time window.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("logs/summary")]
    public Task<Response<JobOccurrenceLogSummaryDto>> GetJobOccurrenceLogSummaryAsync([FromQuery] GetJobOccurrenceLogSummaryQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    #region FailedOccurrences

    /// <summary>
    /// Gets failed occurrences.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.List)]
    [HttpPatch("occurrences/failed")]
    public Task<ListResponse<FailedOccurrenceListDto>> GetFailedOccurrencesAsync(GetFailedOccurrenceListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Get failed occurrence according to failed occurrence id.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.Detail)]
    [HttpGet("occurrences/occurrence/failed")]
    public Task<Response<FailedOccurrenceDetailDto>> GetFailedOccurrenceAsync([FromQuery] GetFailedOccurrenceDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Updates failed occurrence. Only the fields that are sent as isUpdated true are updated.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.Update)]
    [HttpPut("occurrences/occurrence/failed")]
    public Task<Response<List<Guid>>> UpdateFailedOccurrenceAsync(UpdateFailedOccurrenceCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Removes failed occurrence.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.Delete)]
    [HttpDelete("occurrences/occurrence/failed")]
    public Task<Response<List<Guid>>> RemoveFailedOccurrenceAsync([FromBody] DeleteFailedOccurrenceCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    #endregion
}