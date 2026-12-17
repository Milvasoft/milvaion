using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Fulow.Application.Dtos.AlertingDtos;
using Fulow.Application.Features.Ai.Budgets;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Domain;
using Fulow.Infrastructure.Persistence.Context;
using System.Globalization;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAiBudgetGuard"/>
public class AiBudgetGuard(IServiceScopeFactory scopeFactory, IAlertNotifier alertNotifier, TimeProvider timeProvider = null) : IAiBudgetGuard
{
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc/>
    public async Task EnsureAllowedAsync(int projectId, Guid? workflowId, bool hasPrices, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        foreach (var budget in (await LoadAsync(dbContext, projectId, workflowId, cancellationToken)).Where(b => b.Action == AiBudgetAction.Stop))
        {
            // Counting an unknown cost as nothing would let every such call past the limit.
            if (!hasPrices)
                throw new AiBudgetException($"The AI budget '{budget.Name}' stops spending at its limit, but the cost of this call cannot be known: use an AI connection with both prices set. The call was not made.");

            var (spent, _) = await SpentAsync(dbContext, budget, cancellationToken);

            if (spent >= budget.Limit)
                throw new AiBudgetException($"The AI budget '{budget.Name}' is used up ({Format(spent)} of {Format(budget.Limit)}). The call was not made.");
        }
    }

    /// <inheritdoc/>
    public async Task AlertReachedAsync(int projectId, Guid? workflowId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        foreach (var budget in await LoadAsync(dbContext, projectId, workflowId, cancellationToken))
        {
            var (spent, periodStart) = await SpentAsync(dbContext, budget, cancellationToken);

            if (spent < budget.Limit || budget.LastAlertedPeriodStart >= periodStart)
                continue;

            // The update decides which API instance sends the alert.
            var claimed = await dbContext.AiBudgets
                                         .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                         .Where(b => b.Id == budget.Id && (b.LastAlertedPeriodStart == null || b.LastAlertedPeriodStart < periodStart))
                                         .ExecuteUpdateAsync(s => s.SetProperty(b => b.LastAlertedPeriodStart, periodStart), cancellationToken);

            if (claimed == 0)
                continue;

            scope.ServiceProvider.GetService<Fulow.Application.Features.Ai.Agent.BackgroundAgentEvents>()?.Raise(budget.ProjectId, AgentEventType.BudgetReached, $"budget:{budget.Id}:{periodStart:yyyyMMdd}",
                                                                                                                 $"AI budget '{budget.Name}' reached its limit",
                                                                                                                 $"Budget id {budget.Id}: spent {spent} of {budget.Limit} since {periodStart:yyyy-MM-dd} UTC, action {budget.Action}.");

            var consequence = budget.Action == AiBudgetAction.Stop ? "New AI calls are refused until the next period." : "AI calls go on.";

            alertNotifier.SendFireAndForget(AlertType.AiBudgetReached, new AlertPayload
            {
                Title = "AI budget reached",
                Message = $"The AI budget '{budget.Name}' reached its limit: {Format(spent)} of {Format(budget.Limit)} since {periodStart:yyyy-MM-dd} UTC. {consequence}",
                Severity = AlertSeverity.Warning,
                Source = nameof(AiBudgetGuard),
                ProjectId = budget.ProjectId,
                ThreadKey = $"ai-budget-{budget.Id}",
                ActionLink = "/settings/ai-budgets",
                AdditionalData = new { budget.Id, budget.Name, spent, budget.Limit }
            });
        }
    }

    // Calls are checked in background services as well as in requests, so the project is an explicit condition.
    private static Task<List<AiBudget>> LoadAsync(FulowDbContext dbContext, int projectId, Guid? workflowId, CancellationToken cancellationToken)
        => dbContext.AiBudgets
                    .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                    .AsNoTracking()
                    .Where(b => b.ProjectId == projectId && b.IsEnabled && (b.WorkflowId == null || b.WorkflowId == workflowId))
                    .ToListAsync(cancellationToken);

    private async Task<(decimal Spent, DateTime PeriodStart)> SpentAsync(FulowDbContext dbContext, AiBudget budget, CancellationToken cancellationToken)
    {
        var periodStart = AiBudgetPeriods.StartOf(budget.Period, _timeProvider.GetUtcNow().UtcDateTime);

        var spent = await dbContext.AiUsages
                                   .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                   .Where(u => u.ProjectId == budget.ProjectId && u.CreatedAt >= periodStart && (budget.WorkflowId == null || u.WorkflowId == budget.WorkflowId))
                                   .SumAsync(u => u.Cost ?? u.EstimatedCost, cancellationToken);

        return (spent ?? 0m, periodStart);
    }

    private static string Format(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
