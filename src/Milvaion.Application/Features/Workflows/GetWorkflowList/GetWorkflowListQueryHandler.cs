using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.ScheduledJobs.GetUpcomingExecutionList;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.Workflows.GetWorkflowList;

/// <summary>
/// Handles the workflow list query.
/// </summary>
public class GetWorkflowListQueryHandler(IMilvaionRepositoryBase<Workflow> workflowRepository, IOptions<WorkflowEngineOptions> engineOptions) : IInterceptable, IListQueryHandler<GetWorkflowListQuery, WorkflowListDto>
{
    private const int _recentRunCount = 20;

    private readonly IMilvaionRepositoryBase<Workflow> _workflowRepository = workflowRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<WorkflowListDto>> Handle(GetWorkflowListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<Workflow, bool>> predicate = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            if (Guid.TryParse(request.SearchTerm, out var guid))
            {
                predicate = w => w.Id == guid;
            }
            else
            {
                string searchTerm = request.SearchTerm.ToContainsPattern();
                predicate = w => EF.Functions.ILike(w.Name, searchTerm, MilvaionExtensions.LikeEscapeCharacter) ||
                                 EF.Functions.ILike(w.Tags, searchTerm, MilvaionExtensions.LikeEscapeCharacter);
            }
        }

        var response = await _workflowRepository.GetAllAsync(request, condition: predicate, projection: WorkflowListDto.Projection, cancellationToken: cancellationToken);

        if (response.Data?.Count > 0)
            await AddRunsAsync(response.Data, cancellationToken);

        return response;
    }

    /// <summary>
    /// One query for all workflows of the page.
    /// </summary>
    private async Task AddRunsAsync(List<WorkflowListDto> workflows, CancellationToken cancellationToken)
    {
        var ids = workflows.ConvertAll(w => w.Id);
        var now = DateTime.UtcNow;

        var runs = (await _workflowRepository.GetAllAsync(w => ids.Contains(w.Id), projection: w => new
        {
            w.Id,
            ScheduledAt = w.Runs.Where(r => r.Status == WorkflowStatus.Pending && r.ScheduledAt > now).Min(r => r.ScheduledAt),
            Recent = w.Runs.Where(r => r.Status != WorkflowStatus.Pending || r.ScheduledAt == null || r.ScheduledAt <= now)
                           .OrderByDescending(r => r.CreatedAt)
                           .Take(_recentRunCount)
                           .Select(r => new WorkflowRecentRunDto { Id = r.Id, Status = r.Status, StartTime = r.StartTime, DurationMs = r.DurationMs })
                           .ToList()
        }, cancellationToken: cancellationToken)).ToDictionary(w => w.Id);

        foreach (var workflow in workflows)
        {
            if (!runs.TryGetValue(workflow.Id, out var own))
                continue;

            var scheduled = workflow.IsActive
                ? CronProjector.GetNextOccurrence(workflow.CronExpression, workflow.LastScheduledRunAt, now, engineOptions.Value.PollingIntervalSeconds, workflow.TimeZoneId)
                : null;

            workflow.NextRunAt = scheduled == null || own.ScheduledAt < scheduled ? own.ScheduledAt ?? scheduled : scheduled;
            workflow.RecentRuns = own.Recent;

            var durations = own.Recent.Where(r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running) && r.DurationMs.HasValue).Select(r => r.DurationMs.Value).ToList();

            workflow.AverageDurationMs = durations.Count > 0 ? (long)durations.Average() : null;
        }
    }
}
