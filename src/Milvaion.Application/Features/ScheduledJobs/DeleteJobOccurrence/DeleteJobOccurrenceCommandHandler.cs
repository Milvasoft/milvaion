using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.Enums;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.ScheduledJobs.DeleteJobOccurrence;

/// <summary>
/// Handles the deletion of a job occurrence.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteJobOccurrence)]
public record DeleteJobOccurrenceCommandHandler(IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository, Interfaces.Coordination.IStatsStore StatsStore = null) : IInterceptable, ICommandHandler<DeleteJobOccurrenceCommand, List<Guid>>
{
    private readonly IMilvaionRepositoryBase<JobOccurrence> _occurrenceRepository = OccurrenceRepository;

    /// <inheritdoc/>
    public async Task<Response<List<Guid>>> Handle(DeleteJobOccurrenceCommand request, CancellationToken cancellationToken)
    {
        //Get occurrence for validation
        var occurrences = await _occurrenceRepository.GetAllAsync(o => request.OccurrenceIdList.Contains(o.Id), cancellationToken: cancellationToken);

        if (occurrences.IsNullOrEmpty())
            return Response<List<Guid>>.Error(default, "Job occurrence not found");

        var canBeDeletedOccurrences = occurrences.Where(o => o.Status != JobOccurrenceStatus.Running && o.Status != JobOccurrenceStatus.Queued).ToList();

        if (canBeDeletedOccurrences.IsNullOrEmpty())
            return Response<List<Guid>>.Error(default, "Job occurrence not found");

        await _occurrenceRepository.DeleteAsync(canBeDeletedOccurrences, cancellationToken: cancellationToken);

        // The counters the lists and the dashboard read stay those of the rows that exist.
        if (StatsStore != null)
        {
            await StatsStore.DecrementTotalOccurrencesAsync(canBeDeletedOccurrences.Count, CancellationToken.None);

            foreach (var group in canBeDeletedOccurrences.GroupBy(o => o.Status))
                await StatsStore.DecrementStatusCounterAsync(group.Key, group.Count(), CancellationToken.None);
        }

        // Return deleted job IDs
        var response = Response<List<Guid>>.Success([.. canBeDeletedOccurrences.Select(o => o.Id)], $"Deletion successful for {canBeDeletedOccurrences.Count} executions.");

        var cannotDeletedOccurrences = occurrences.Where(o => o.Status == JobOccurrenceStatus.Running || o.Status == JobOccurrenceStatus.Queued).ToList();

        if (!cannotDeletedOccurrences.IsNullOrEmpty())
            response.AddMessage($"{cannotDeletedOccurrences.Count} occurrences cannot delete because they are running or queued.", MessageType.Warning);

        return response;
    }
}
