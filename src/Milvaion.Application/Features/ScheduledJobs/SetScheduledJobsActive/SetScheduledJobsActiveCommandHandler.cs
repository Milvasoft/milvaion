using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Utils;
using Milvasoft.Interception.Interceptors.Logging;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.ScheduledJobs.SetScheduledJobsActive;

/// <summary>
/// Switches many jobs on or off. Applies the same rules as switching one job in the job form: a job switched off leaves
/// the schedule at once, a recurring job switched on is scheduled at its next cron run (never at a past time) and starts
/// with a clean failure count. One activity log entry records the operation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.SetScheduledJobsActive)]
public record SetScheduledJobsActiveCommandHandler(IMilvaionRepositoryBase<ScheduledJob> ScheduledJobRepository,
                                                   ISchedulerStore SchedulerStore) : IInterceptable, ICommandHandler<SetScheduledJobsActiveCommand, SetScheduledJobsActiveResult>
{
    /// <inheritdoc/>
    public async Task<Response<SetScheduledJobsActiveResult>> Handle(SetScheduledJobsActiveCommand request, CancellationToken cancellationToken)
    {
        // The repository applies the project filter: only jobs of the current project are seen.
        var jobs = await ScheduledJobRepository.GetAllAsync(condition: BuildFilter(request),
                                                            projection: j => new ScheduledJob
                                                            {
                                                                Id = j.Id,
                                                                IsActive = j.IsActive,
                                                                IsExternal = j.IsExternal,
                                                                Tags = j.Tags,
                                                                CronExpression = j.CronExpression,
                                                                ExecuteAt = j.ExecuteAt,
                                                                CompletedAt = j.CompletedAt,
                                                                TimeZoneId = j.TimeZoneId,
                                                                AutoDisableSettings = j.AutoDisableSettings
                                                            },
                                                            cancellationToken: cancellationToken);

        // The query matched the tag as a substring; keep only exact tags.
        if (!string.IsNullOrWhiteSpace(request.Tag))
        {
            var tag = request.Tag.Trim();
            jobs = [.. jobs.Where(j => SplitTags(j.Tags).Contains(tag, StringComparer.OrdinalIgnoreCase))];
        }

        var result = new SetScheduledJobsActiveResult
        {
            Matched = jobs.Count,
            SkippedExternal = jobs.Count(j => j.IsExternal)
        };

        var targets = jobs.Where(j => !j.IsExternal && j.IsActive != request.IsActive).ToList();

        if (targets.Count == 0)
            return Response<SetScheduledJobsActiveResult>.Success(result);

        var now = DateTime.UtcNow;

        if (!request.IsActive)
        {
            var ids = targets.Select(j => j.Id).ToList();

            await ScheduledJobRepository.ExecuteUpdateAsync(j => ids.Contains(j.Id) && j.IsActive,
                                                            new SetPropertyBuilder<ScheduledJob>().SetPropertyValue(j => j.IsActive, false),
                                                            cancellationToken: cancellationToken);

            await SchedulerStore.RemoveFromScheduledSetBulkAsync(ids, cancellationToken);

            foreach (var id in ids)
                await SchedulerStore.UpdateCachedJobFieldsAsync(id, new Dictionary<string, object> { ["IsActive"] = bool.FalseString }, cancellationToken);

            result.ChangedJobIds = ids;
        }
        else
        {
            foreach (var job in targets)
            {
                // Same rule as the job form: a recurring job comes back at its next cron run, not at the frozen ExecuteAt.
                DateTime? runAt = null;

                if (!string.IsNullOrWhiteSpace(job.CronExpression))
                {
                    if (ZonedCron.TryParse(job.CronExpression, out var cron))
                        runAt = ZonedCron.GetNextOccurrence(cron, now, ZonedCron.ResolveTimeZone(job.TimeZoneId));
                }
                else if (!job.CompletedAt.HasValue)
                {
                    // A one-time job that has not run yet keeps its time; one that is overdue runs now.
                    runAt = job.ExecuteAt;
                }

                // A job that comes back on starts with a clean failure count, otherwise its first failure disables it again.
                var autoDisable = new JobAutoDisableSettings
                {
                    Enabled = job.AutoDisableSettings?.Enabled,
                    Threshold = job.AutoDisableSettings?.Threshold,
                    FailureWindowMinutes = job.AutoDisableSettings?.FailureWindowMinutes,
                    LastFailureTime = job.AutoDisableSettings?.LastFailureTime
                };

                var builder = new SetPropertyBuilder<ScheduledJob>().SetPropertyValue(j => j.IsActive, true)
                                                                    .SetPropertyValue(j => j.AutoDisableSettings, autoDisable);

                if (runAt.HasValue && !string.IsNullOrWhiteSpace(job.CronExpression))
                    builder = builder.SetPropertyValue(j => j.ExecuteAt, runAt.Value);

                var jobId = job.Id;
                var affected = await ScheduledJobRepository.ExecuteUpdateAsync(j => j.Id == jobId && !j.IsActive, builder, cancellationToken: cancellationToken);

                if (affected == 0)
                    continue;

                var cacheUpdates = new Dictionary<string, object> { ["IsActive"] = bool.TrueString };

                if (runAt.HasValue)
                {
                    cacheUpdates["ExecuteAt"] = runAt.Value.ToString("O");
                    await SchedulerStore.AddToScheduledSetAsync(jobId, runAt.Value, cancellationToken);
                }

                await SchedulerStore.UpdateCachedJobFieldsAsync(jobId, cacheUpdates, cancellationToken);

                result.ChangedJobIds.Add(jobId);
            }
        }

        result.Changed = result.ChangedJobIds.Count;

        return Response<SetScheduledJobsActiveResult>.Success(result);
    }

    private static Expression<Func<ScheduledJob, bool>> BuildFilter(SetScheduledJobsActiveCommand request)
    {
        if (request.All)
            return j => j.OwnerWorkflowId == null;

        var ids = request.JobIds?.Count > 0 ? request.JobIds : null;
        var tagPattern = string.IsNullOrWhiteSpace(request.Tag) ? null : request.Tag.Trim().ToContainsPattern();
        var workerId = string.IsNullOrWhiteSpace(request.WorkerId) ? null : request.WorkerId.Trim();

        // Jobs of inline workflow steps run only as their step.
        return j => j.OwnerWorkflowId == null
                    && (ids == null || ids.Contains(j.Id))
                    && (tagPattern == null || EF.Functions.ILike(j.Tags, tagPattern, MilvaionExtensions.LikeEscapeCharacter))
                    && (workerId == null || j.WorkerId == workerId);
    }

    private static IEnumerable<string> SplitTags(string tags) => (tags ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
