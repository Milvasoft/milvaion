using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Utils;

namespace Milvaion.Application.Features.ScheduledJobs.GetJobOccurenceListCursor;

/// <summary>
/// Handles the job occurrence list operation.
/// </summary>
/// <param name="milvaionDbContextAccessor"></param>
/// <param name="redisStatsService"></param>
public class GetJobOccurenceListCursorQueryHandler(IMilvaionDbContextAccessor milvaionDbContextAccessor, IStatsStore redisStatsService, IProjectContext projectContext = null) : IInterceptable, IQueryHandler<GetJobOccurenceListCursorQuery, CursorListResponse<JobOccurrenceListDto>>
{
    private readonly IMilvaionDbContextAccessor _milvaionDbContextAccessor = milvaionDbContextAccessor;
    private readonly IStatsStore _redisStatsService = redisStatsService;

    /// <summary>
    /// Executions of a project are counted up to this many.
    /// </summary>
    public const int ProjectCountCap = 100_000;

    /// <inheritdoc/>
    public async Task<Response<CursorListResponse<JobOccurrenceListDto>>> Handle(GetJobOccurenceListCursorQuery request, CancellationToken cancellationToken)
    {
        var manualCount = await JobOccurrenceListSearch.GetCountFromStatsAsync(request.Filtering, request.SearchTerm, _redisStatsService, cancellationToken, projectContext);

        var context = _milvaionDbContextAccessor.GetDbContext();

        var response = await context.Set<JobOccurrence>().Where(JobOccurrenceListSearch.BuildPredicate(request.SearchTerm)).ToCursorListResponseAsync(request, JobOccurrenceListDto.Projection, cancellationToken: cancellationToken);

        response.TotalDataCount = manualCount ?? response.TotalDataCount;

        // The instance-wide counters cannot answer for a project other than Default, and a cursor page does not count.
        // Count that project's rows, capped: the table can be very large.
        if (manualCount is null && response.TotalDataCount is not > 0 && projectContext?.BypassFilter == false)
            response.TotalDataCount = await context.Set<JobOccurrence>().Where(JobOccurrenceListSearch.BuildPredicate(request.SearchTerm))
                                                                       .Take(ProjectCountCap)
                                                                       .CountAsync(cancellationToken);

        return Response<CursorListResponse<JobOccurrenceListDto>>.Success(response);
    }
}