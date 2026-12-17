using Microsoft.EntityFrameworkCore;
using Fulow.Application.Dtos.ScheduledJobDtos;
using Fulow.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Utils;

namespace Fulow.Application.Features.ScheduledJobs.GetJobOccurenceList;

/// <summary>
/// Handles the job occurrence list operation.
/// </summary>
/// <param name="fulowDbContextAccessor"></param>
/// <param name="redisStatsService"></param>
public class GetJobOccurrenceListQueryHandler(IFulowDbContextAccessor fulowDbContextAccessor, IStatsStore redisStatsService, IProjectContext projectContext = null) : IInterceptable, IListQueryHandler<GetJobOccurrenceListQuery, JobOccurrenceListDto>
{
    private readonly IFulowDbContextAccessor _fulowDbContextAccessor = fulowDbContextAccessor;
    private readonly IStatsStore _redisStatsService = redisStatsService;

    /// <inheritdoc/>
    public async Task<ListResponse<JobOccurrenceListDto>> Handle(GetJobOccurrenceListQuery request, CancellationToken cancellationToken)
    {
        var manualCount = await JobOccurrenceListSearch.GetCountFromStatsAsync(request.Filtering, request.SearchTerm, _redisStatsService, cancellationToken, projectContext);

        var context = _fulowDbContextAccessor.GetDbContext();

        var response = await context.Set<JobOccurrence>().Where(JobOccurrenceListSearch.BuildPredicate(request.SearchTerm)).ToListResponseAsync(request, JobOccurrenceListDto.Projection, manualCount, cancellationToken: cancellationToken);

        return response;
    }
}