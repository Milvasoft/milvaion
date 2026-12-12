using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Workflows;

/// <summary>
/// Marks runs in the database, where every engine instance claims them, and wakes the instances over the signal bus.
/// The mark is what counts; the signal only saves the wait for the next poll.
/// </summary>
public sealed class WorkflowEngineSignal(IServiceScopeFactory scopeFactory, ISignalBus signals, ILoggerFactory loggerFactory) : IWorkflowEngineSignal
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkflowEngineSignal>();

    /// <inheritdoc/>
    public async Task RunsChangedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken = default)
    {
        if (runIds == null || runIds.Count == 0)
            return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var now = DateTime.UtcNow;
        var ids = runIds.Distinct().ToArray();

        // Raw SQL, so no project filter hides runs: the callers are background services and the engine. The rows are
        // locked in the order of their ids, the order an engine pass locks its runs in: a writer that took them in the
        // order of the table would hold one run of a pass while it waits for another, and deadlock with it.
        var marked = await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
            FROM (SELECT "Id" FROM "WorkflowRuns"
                  WHERE "Id" = ANY({ids}) AND "Status" IN (0, 1) AND ("NextEvaluationAt" IS NULL OR "NextEvaluationAt" > {now})
                  ORDER BY "Id"
                  FOR NO KEY UPDATE) changed
            WHERE r."Id" = changed."Id"
            """, cancellationToken);

        // A run already due (its evaluation time has passed) is not marked again, but it still waits for the engine's next
        // poll: wake the engine for it too.
        if (marked > 0 || await dbContext.WorkflowRuns.IgnoreQueryFilters().AnyAsync(r => ids.Contains(r.Id) && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running), cancellationToken))
            await WakeAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task AgentWorkEndedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken = default)
    {
        if (runIds == null || runIds.Count == 0)
            return;

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var now = DateTime.UtcNow;
        var ids = runIds.Distinct().ToArray();

        // Step runs locked in the order of their ids, like an engine pass locks them.
        await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE "WorkflowStepRuns" s SET "WakeAt" = {now}
            FROM (SELECT "Id" FROM "WorkflowStepRuns"
                  WHERE "RunId" = ANY({ids}) AND "NodeType" = {(int)WorkflowNodeType.Agent} AND "Iteration" = 0 AND "Status" = {(int)WorkflowStepStatus.Running}
                  ORDER BY "Id"
                  FOR NO KEY UPDATE) agents
            WHERE s."Id" = agents."Id"
            """, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task WakeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await signals.PublishAsync(IWorkflowEngineSignal.ChannelName, string.Empty, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The instances find the runs on their next poll.
            _logger.Debug(ex, "Could not wake the workflow engine");
        }
    }
}
