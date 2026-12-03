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
        var ids = runIds.Distinct().ToList();

        // The project filter must not hide runs: the callers are background services and the engine.
        var marked = await dbContext.WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                 .Where(r => ids.Contains(r.Id) && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running))
                                                 .Where(r => r.NextEvaluationAt == null || r.NextEvaluationAt > now)
                                                 .ExecuteUpdateAsync(s => s.SetProperty(r => r.NextEvaluationAt, now), cancellationToken);

        if (marked > 0)
            await WakeAsync(cancellationToken);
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
