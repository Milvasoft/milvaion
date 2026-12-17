using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Fulow.Application.Dtos.AiUsageDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.Ai.Usage;

/// <summary>
/// AI usage of the current project, added up by connection, workflow and workflow run.
/// </summary>
public record GetAiUsageSummaryQuery : IQuery<AiUsageSummaryDto>
{
    /// <summary>Start of the range (UTC). 30 days before the end when empty.</summary>
    public DateTime? From { get; set; }

    /// <summary>End of the range (UTC, exclusive). Now when empty.</summary>
    public DateTime? To { get; set; }

    /// <summary>Only the usage of this workflow.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>Only the usage of this workflow run.</summary>
    public Guid? WorkflowRunId { get; set; }
}

/// <summary>
/// Usage summary validations.
/// </summary>
public sealed class GetAiUsageSummaryQueryValidator : AbstractValidator<GetAiUsageSummaryQuery>
{
    ///<inheritdoc cref="GetAiUsageSummaryQueryValidator"/>
    public GetAiUsageSummaryQueryValidator() => RuleFor(q => q).Must(q => q.From == null || q.To == null || q.From < q.To).WithMessage("The start must be before the end.");
}

/// <summary>
/// Handles the usage summary.
/// </summary>
public class GetAiUsageSummaryQueryHandler(IFulowDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiUsageSummaryQuery, AiUsageSummaryDto>
{
    private const int _maxRuns = 50;

    /// <inheritdoc/>
    public async Task<Response<AiUsageSummaryDto>> Handle(GetAiUsageSummaryQuery request, CancellationToken cancellationToken)
    {
        var to = ToUtc(request.To) ?? DateTime.UtcNow;
        var from = ToUtc(request.From) ?? to.AddDays(-30);

        var dbContext = dbContextAccessor.GetDbContext();
        var usage = dbContext.Set<AiUsage>().AsNoTracking().Where(u => u.CreatedAt >= from && u.CreatedAt < to);

        if (request.WorkflowId is { } workflowId)
            usage = usage.Where(u => u.WorkflowId == workflowId);

        if (request.WorkflowRunId is { } runId)
            usage = usage.Where(u => u.WorkflowRunId == runId);

        var connections = await usage.GroupBy(u => new { u.ConnectionId, u.ConnectionName })
                                     .Select(g => new AiUsageGroupDto
                                     {
                                         Id = g.Key.ConnectionId,
                                         Name = g.Key.ConnectionName,
                                         Calls = g.Count(),
                                         InputTokens = g.Sum(u => u.InputTokens ?? 0),
                                         OutputTokens = g.Sum(u => u.OutputTokens ?? 0),
                                         CacheReadTokens = g.Sum(u => u.CacheReadTokens ?? 0),
                                         CacheWriteTokens = g.Sum(u => u.CacheWriteTokens ?? 0),
                                         CacheSaving = g.Sum(u => ((u.CacheReadTokens ?? 0) * ((u.InputPricePerMillion ?? 0) - (u.CacheReadPricePerMillion ?? u.InputPricePerMillion ?? 0))
                                                                   - (u.CacheWriteTokens ?? 0) * ((u.CacheWritePricePerMillion ?? u.InputPricePerMillion ?? 0) - (u.InputPricePerMillion ?? 0))) / 1_000_000m),
                                         Cost = g.Sum(u => u.Cost),
                                         UnknownCostCalls = g.Count(u => u.Cost == null)
                                     })
                                     .ToListAsync(cancellationToken);

        var workflows = await usage.Where(u => u.WorkflowId != null)
                                   .GroupBy(u => u.WorkflowId)
                                   .Select(g => new AiUsageGroupDto
                                   {
                                       Id = g.Key,
                                       Calls = g.Count(),
                                       InputTokens = g.Sum(u => u.InputTokens ?? 0),
                                       OutputTokens = g.Sum(u => u.OutputTokens ?? 0),
                                       CacheReadTokens = g.Sum(u => u.CacheReadTokens ?? 0),
                                       CacheWriteTokens = g.Sum(u => u.CacheWriteTokens ?? 0),
                                       Cost = g.Sum(u => u.Cost),
                                       UnknownCostCalls = g.Count(u => u.Cost == null)
                                   })
                                   .ToListAsync(cancellationToken);

        var runs = await usage.Where(u => u.WorkflowRunId != null)
                              .GroupBy(u => new { u.WorkflowRunId, u.WorkflowId })
                              .Select(g => new AiUsageRunDto
                              {
                                  RunId = g.Key.WorkflowRunId.Value,
                                  WorkflowId = g.Key.WorkflowId,
                                  LastCallAt = g.Max(u => u.CreatedAt),
                                  Calls = g.Count(),
                                  InputTokens = g.Sum(u => u.InputTokens ?? 0),
                                  OutputTokens = g.Sum(u => u.OutputTokens ?? 0),
                                  CacheReadTokens = g.Sum(u => u.CacheReadTokens ?? 0),
                                  CacheWriteTokens = g.Sum(u => u.CacheWriteTokens ?? 0),
                                  Cost = g.Sum(u => u.Cost),
                                  UnknownCostCalls = g.Count(u => u.Cost == null)
                              })
                              .OrderByDescending(r => r.LastCallAt)
                              .Take(_maxRuns)
                              .ToListAsync(cancellationToken);

        var workflowIds = workflows.Select(w => w.Id).Concat(runs.Select(r => r.WorkflowId)).Where(id => id != null).Select(id => id.Value).Distinct().ToList();

        var names = await dbContext.Set<Workflow>()
                                   .Where(w => workflowIds.Contains(w.Id))
                                   .Select(w => new { w.Id, w.Name })
                                   .ToDictionaryAsync(w => w.Id, w => w.Name, cancellationToken);

        foreach (var workflow in workflows)
            workflow.Name = names.GetValueOrDefault(workflow.Id.Value);

        foreach (var run in runs.Where(r => r.WorkflowId != null))
            run.WorkflowName = names.GetValueOrDefault(run.WorkflowId.Value);

        var project = new AiUsageTotalsDto
        {
            Calls = connections.Sum(c => c.Calls),
            InputTokens = connections.Sum(c => c.InputTokens),
            OutputTokens = connections.Sum(c => c.OutputTokens),
            CacheReadTokens = connections.Sum(c => c.CacheReadTokens),
            CacheWriteTokens = connections.Sum(c => c.CacheWriteTokens),
            CacheSaving = connections.Sum(c => c.CacheSaving),
            Cost = connections.Sum(c => c.Cost ?? 0m),
            UnknownCostCalls = connections.Sum(c => c.UnknownCostCalls)
        };

        foreach (var totals in connections.Concat<AiUsageTotalsDto>(workflows).Concat(runs).Append(project))
            totals.Cost = KnownCost(totals);

        return Response<AiUsageSummaryDto>.Success(new AiUsageSummaryDto
        {
            From = from,
            To = to,
            Project = project,
            Connections = [.. connections.OrderByDescending(c => c.Cost ?? 0m).ThenByDescending(c => c.Calls)],
            Workflows = [.. workflows.OrderByDescending(w => w.Cost ?? 0m).ThenByDescending(w => w.Calls)],
            Runs = runs
        });
    }

    /// <summary>
    /// The cost, or null when no call's cost is known: the database adds up nothing to zero.
    /// </summary>
    internal static decimal? KnownCost(AiUsageTotalsDto totals) => totals.Calls > 0 && totals.UnknownCostCalls == totals.Calls ? null : totals.Cost ?? 0m;

    private static DateTime? ToUtc(DateTime? value) => value switch
    {
        null => null,
        { Kind: DateTimeKind.Local } local => local.ToUniversalTime(),
        { } other => DateTime.SpecifyKind(other, DateTimeKind.Utc)
    };
}
