using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.AiBudgetDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// Lists the AI budgets of the current project with what is used of them.
/// </summary>
public record GetAiBudgetListQuery : IQuery<List<AiBudgetDto>>;

/// <summary>
/// Handles the budget list.
/// </summary>
public class GetAiBudgetListQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiBudgetListQuery, List<AiBudgetDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<AiBudgetDto>>> Handle(GetAiBudgetListQuery request, CancellationToken cancellationToken)
    {
        var dbContext = dbContextAccessor.GetDbContext();
        var workflows = dbContext.Set<Workflow>();

        var budgets = await dbContext.Set<AiBudget>()
                                     .AsNoTracking()
                                     .OrderBy(b => b.Name)
                                     .Select(b => new AiBudgetDto
                                     {
                                         Id = b.Id,
                                         Name = b.Name,
                                         WorkflowId = b.WorkflowId,
                                         WorkflowName = workflows.Where(w => w.Id == b.WorkflowId).Select(w => w.Name).FirstOrDefault(),
                                         Period = b.Period,
                                         Limit = b.Limit,
                                         Action = b.Action,
                                         IsEnabled = b.IsEnabled
                                     })
                                     .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;

        foreach (var budget in budgets)
        {
            budget.PeriodStart = AiBudgetPeriods.StartOf(budget.Period, now);

            var usage = dbContext.Set<AiUsage>().Where(u => u.CreatedAt >= budget.PeriodStart && (budget.WorkflowId == null || u.WorkflowId == budget.WorkflowId));

            budget.Spent = await usage.SumAsync(u => u.Cost ?? u.EstimatedCost, cancellationToken) ?? 0m;
            budget.UnknownCostCalls = await usage.CountAsync(u => u.Cost == null, cancellationToken);
        }

        return Response<List<AiBudgetDto>>.Success(budgets);
    }
}
