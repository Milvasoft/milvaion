using Milvaion.Application.Dtos.ExclusionCalendarDtos;
using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvaion.Application.Interfaces.Redis;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Enums;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.ScheduledJobs.GetScheduledJobDetail;

/// <summary>
/// Handles the scheduledjob detail operation.
/// </summary>
/// <param name="scheduledjobRepository"></param>
/// <param name="exclusionCalendarRepository"></param>
/// <param name="redisSchedulerService"></param>
public class GetScheduledJobDetailQueryHandler(IMilvaionRepositoryBase<ScheduledJob> scheduledjobRepository,
                                               IMilvaionRepositoryBase<ExclusionCalendar> exclusionCalendarRepository,
                                               IRedisSchedulerService redisSchedulerService) : IInterceptable, IQueryHandler<GetScheduledJobDetailQuery, ScheduledJobDetailDto>
{
    private readonly IMilvaionRepositoryBase<ScheduledJob> _scheduledjobRepository = scheduledjobRepository;
    private readonly IMilvaionRepositoryBase<ExclusionCalendar> _exclusionCalendarRepository = exclusionCalendarRepository;
    private readonly IRedisSchedulerService _redisSchedulerService = redisSchedulerService;

    /// <inheritdoc/>
    public async Task<Response<ScheduledJobDetailDto>> Handle(GetScheduledJobDetailQuery request, CancellationToken cancellationToken)
    {
        var scheduledjob = await _scheduledjobRepository.GetByIdAsync(request.JobId, projection: ScheduledJobDetailDto.Projection, cancellationToken: cancellationToken);

        if (scheduledjob == null)
            return Response<ScheduledJobDetailDto>.Success(scheduledjob, MessageKey.JobNotFound, MessageType.Warning);

        var storedExecuteAt = scheduledjob.ExecuteAt;

        scheduledjob.ExecuteAt = await _redisSchedulerService.GetScheduledTimeAsync(scheduledjob.Id, cancellationToken);

        // An inactive one-time job is not on the schedule, but it still has a run time: show the stored one, so the
        // edit form does not come up empty. A recurring job's stored value is stale, so it stays empty.
        if (scheduledjob.ExecuteAt is null && string.IsNullOrWhiteSpace(scheduledjob.CronExpression))
            scheduledjob.ExecuteAt = storedExecuteAt;

        scheduledjob.ExclusionCalendars = [];

        if (scheduledjob.ExclusionCalendarIds?.Count > 0)
        {
            var ids = scheduledjob.ExclusionCalendarIds;

            var calendars = await _exclusionCalendarRepository.GetAllAsync(c => ids.Contains(c.Id),
                                                                           projection: c => new ExclusionCalendar { Id = c.Id, Name = c.Name },
                                                                           cancellationToken: cancellationToken);

            var names = calendars.ToDictionary(c => c.Id, c => c.Name);

            scheduledjob.ExclusionCalendars = [.. ids.Where(names.ContainsKey).Select(id => new ExclusionCalendarRefDto { Id = id, Name = names[id] })];
        }

        return Response<ScheduledJobDetailDto>.Success(scheduledjob);
    }
}
