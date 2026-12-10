using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.ScheduledJobs.DeleteScheduledJob;

/// <summary>
/// Handles the deletion of the scheduledjob.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteScheduledJob)]
public record DeleteScheduledJobCommandHandler(IMilvaionRepositoryBase<ScheduledJob> ScheduledJobRepository,
                                               IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository,
                                               ISchedulerStore RedisSchedulerService,
                                               ICancellationBus RedisCancellationService,
                                               IJobOccurrenceEventPublisher EventPublisher) : IInterceptable, ICommandHandler<DeleteScheduledJobCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteScheduledJobCommand request, CancellationToken cancellationToken)
    {
        var hasOccurrenceInFlight = await OccurrenceRepository.AnyAsync(o => o.JobId == request.JobId
                                                                            && (o.Status == JobOccurrenceStatus.Running
                                                                                || o.Status == JobOccurrenceStatus.Queued),
                                                                       cancellationToken: cancellationToken);

        if (hasOccurrenceInFlight)
            return Response<Guid>.Error(default, "Cannot delete a running or queued job");

        var scheduledjob = await ScheduledJobRepository.GetByIdAsync(request.JobId, cancellationToken: cancellationToken);

        if (scheduledjob == null)
            return Response<Guid>.Error(default, MessageKey.JobNotFound);

        if (scheduledjob.OwnerWorkflowId != null)
            return Response<Guid>.Error(default, "This job carries out an inline step of a workflow. Change it in the workflow, or promote it to a job of its own there.");

        // 1. Remove from Redis ZSET
        await RedisSchedulerService.RemoveFromScheduledSetAsync(request.JobId, cancellationToken);

        // 2. Remove from Redis cache
        await RedisSchedulerService.RemoveCachedJobAsync(request.JobId, cancellationToken);

        // 3. Delete from database
        await ScheduledJobRepository.DeleteAsync(scheduledjob, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.JobId);
    }
}
