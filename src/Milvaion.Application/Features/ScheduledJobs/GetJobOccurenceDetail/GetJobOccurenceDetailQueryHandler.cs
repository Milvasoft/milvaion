using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvaion.Application.Interfaces;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Enums;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.ScheduledJobs.GetJobOccurenceDetail;

/// <summary>
/// Handles the job occurrence detail operation.
/// </summary>
/// <remarks>
/// The logs are read in a query of their own. Inside the projection, "the latest N logs of this occurrence" is translated
/// to ROW_NUMBER() over every row of JobOccurrenceLogs before the join filters it down to one occurrence, which on a large
/// log table took seconds. Filtered by OccurrenceId first, the index answers it.
/// </remarks>
/// <param name="jobOccurrenceRepository"></param>
/// <param name="dbContextAccessor"></param>
public class GetJobOccurrenceDetailQueryHandler(IMilvaionRepositoryBase<JobOccurrence> jobOccurrenceRepository, IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetJobOccurrenceDetailQuery, JobOccurrenceDetailDto>
{
    private readonly IMilvaionRepositoryBase<JobOccurrence> _jobOccurrenceRepository = jobOccurrenceRepository;

    /// <inheritdoc/>
    public async Task<Response<JobOccurrenceDetailDto>> Handle(GetJobOccurrenceDetailQuery request, CancellationToken cancellationToken)
    {
        var occurrence = await _jobOccurrenceRepository.GetByIdAsync(request.OccurrenceId, projection: JobOccurrenceDetailDto.Projection, cancellationToken: cancellationToken);

        if (occurrence == null)
            return Response<JobOccurrenceDetailDto>.Success(occurrence, MessageKey.JobNotFound, MessageType.Warning);

        occurrence.Logs = await dbContextAccessor.GetDbContext()
                                                 .Set<JobOccurrenceLog>()
                                                 .AsNoTracking()
                                                 .Where(l => l.OccurrenceId == request.OccurrenceId)
                                                 .OrderByDescending(l => l.Timestamp)
                                                 .Take(JobOccurrenceDetailDto.MaxLogsInDetail)
                                                 .ToListAsync(cancellationToken);

        return Response<JobOccurrenceDetailDto>.Success(occurrence);
    }
}
