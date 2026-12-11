using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// The rows of event triggers: who works on which trigger (a lease in the row, claimed with <c>FOR UPDATE SKIP LOCKED</c>
/// like the workflow engine claims runs), their state, and the events they handled.
/// </summary>
/// <remarks>
/// Writes of the state are fenced by the lease: an instance whose lease another one took over writes nothing.
/// </remarks>
public sealed class EventTriggerStore(IServiceScopeFactory scopeFactory, TimeProvider timeProvider) : IEventTriggerStore
{
    /// <summary>
    /// Longest error kept.
    /// </summary>
    public const int MaxErrorLength = 2000;

    /// <summary>
    /// Takes triggers of the kinds that are due and that nobody holds (or whose holder's lease expired), on active
    /// workflows of projects that are not archived.
    /// </summary>
    /// <param name="kinds">Kinds to take.</param>
    /// <param name="instanceId">Who takes them.</param>
    /// <param name="lease">How long the lease lasts.</param>
    /// <param name="limit">Most to take.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The triggers taken.</returns>
    public async Task<List<WorkflowTrigger>> ClaimAsync(WorkflowTriggerKind[] kinds, string instanceId, TimeSpan lease, int limit, CancellationToken cancellationToken)
    {
        if (limit <= 0)
            return [];

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var until = now + lease;
        var kindValues = kinds.Select(k => (short)k).ToArray();

        var ids = await dbContext.Database.SqlQuery<Guid>($"""
            UPDATE "WorkflowTriggers" t SET "LeasedBy" = {instanceId}, "LeaseExpiresAt" = {until}
            FROM (SELECT tr."Id"
                  FROM "WorkflowTriggers" tr
                  JOIN "Workflows" w ON w."Id" = tr."WorkflowId"
                  JOIN "Projects" p ON p."Id" = tr."ProjectId"
                  WHERE tr."Kind" = ANY({kindValues}) AND tr."IsEnabled" AND w."IsActive" AND p."ArchivedAt" IS NULL
                    AND (tr."LeaseExpiresAt" IS NULL OR tr."LeaseExpiresAt" < {now})
                    AND (tr."NextCheckAt" IS NULL OR tr."NextCheckAt" <= {now})
                  ORDER BY tr."NextCheckAt" NULLS FIRST, tr."Id"
                  LIMIT {limit}
                  FOR UPDATE OF tr SKIP LOCKED) c
            WHERE t."Id" = c."Id"
            RETURNING t."Id" AS "Value"
            """).ToListAsync(cancellationToken);

        if (ids.Count == 0)
            return [];

        return await dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(t => ids.Contains(t.Id)).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Renews the leases of the triggers an instance holds.
    /// </summary>
    /// <returns>The triggers still held, enabled, on an active workflow of a project that is not archived; with their
    /// current settings, so a holder sees changes.</returns>
    public async Task<List<WorkflowTrigger>> RenewAsync(IReadOnlyCollection<Guid> triggerIds, string instanceId, TimeSpan lease, CancellationToken cancellationToken)
    {
        if (triggerIds.Count == 0)
            return [];

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var until = timeProvider.GetUtcNow().UtcDateTime + lease;
        var ids = triggerIds.ToArray();

        await dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .Where(t => ids.Contains(t.Id) && t.LeasedBy == instanceId)
                                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeaseExpiresAt, until), cancellationToken);

        return await (from t in dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                      join w in dbContext.Workflows.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]) on t.WorkflowId equals w.Id
                      join p in dbContext.Projects on t.ProjectId equals p.Id
                      where ids.Contains(t.Id) && t.LeasedBy == instanceId && t.IsEnabled && w.IsActive && p.ArchivedAt == null
                      select t).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Gives a trigger up, and says when it is due next.
    /// </summary>
    public async Task ReleaseAsync(Guid triggerId, string instanceId, DateTime? nextCheckAt, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        await dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .Where(t => t.Id == triggerId && t.LeasedBy == instanceId)
                                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeasedBy, (string)null)
                                                                  .SetProperty(t => t.LeaseExpiresAt, (DateTime?)null)
                                                                  .SetProperty(t => t.NextCheckAt, nextCheckAt), cancellationToken);
    }

    /// <summary>
    /// Writes what a check found. Only the holder of the lease writes; a null <paramref name="instanceId"/> writes
    /// without the fence (flow triggers, which nobody holds).
    /// </summary>
    /// <param name="triggerId">The trigger.</param>
    /// <param name="instanceId">Holder of the lease, or null.</param>
    /// <param name="change">What changed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task SaveStateAsync(Guid triggerId, string instanceId, TriggerStateChange change, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var error = change.Error is { Length: > MaxErrorLength } text ? text[..MaxErrorLength] : change.Error;

        // An update without a column to set is refused by EF Core; there is nothing to write.
        if (!change.Checked && error == null && !change.ClearError && !change.SetWatermark && !change.SetRuntimeState)
            return;

        await dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .Where(t => t.Id == triggerId && (instanceId == null || t.LeasedBy == instanceId))
                                        .ExecuteUpdateAsync(s =>
                                        {
                                            if (change.Checked)
                                                s.SetProperty(t => t.LastCheckedAt, now);

                                            if (error != null)
                                            {
                                                s.SetProperty(t => t.LastError, error);
                                                s.SetProperty(t => t.LastErrorAt, now);
                                            }
                                            else if (change.ClearError)
                                            {
                                                s.SetProperty(t => t.LastError, (string)null);
                                            }

                                            if (change.SetWatermark)
                                                s.SetProperty(t => t.Watermark, change.Watermark);

                                            if (change.SetRuntimeState)
                                                s.SetProperty(t => t.RuntimeState, change.RuntimeState);
                                        }, cancellationToken);
    }

    /// <summary>
    /// Marks an event as handled. False when it already was; then it is marked as seen again.
    /// </summary>
    public async Task<bool> TryAddEventAsync(Guid triggerId, string key, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (await dbContext.Database.ExecuteSqlAsync($"""
                INSERT INTO "WorkflowTriggerFirings" ("TriggerId", "Key", "FiredAt", "SeenAt") VALUES ({triggerId}, {key}, {now}, {now}) ON CONFLICT DO NOTHING
                """, cancellationToken) == 1)
            return true;

        await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId && f.Key == key).ExecuteUpdateAsync(s => s.SetProperty(f => f.SeenAt, now), cancellationToken);

        return false;
    }

    /// <summary>
    /// The keys of events that were already handled, of those given. Marks them as seen.
    /// </summary>
    public async Task<HashSet<string>> SeenAsync(Guid triggerId, IReadOnlyCollection<string> keys, CancellationToken cancellationToken)
    {
        if (keys.Count == 0)
            return [];

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var list = keys.ToArray();

        await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId && list.Contains(f.Key)).ExecuteUpdateAsync(s => s.SetProperty(f => f.SeenAt, now), cancellationToken);

        return [.. await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId && list.Contains(f.Key)).Select(f => f.Key).ToListAsync(cancellationToken)];
    }

    /// <summary>
    /// Records the run an event started.
    /// </summary>
    public async Task SetRunAsync(Guid triggerId, string key, Guid runId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var now = timeProvider.GetUtcNow().UtcDateTime;

        await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId && f.Key == key).ExecuteUpdateAsync(s => s.SetProperty(f => f.RunId, runId), cancellationToken);

        await dbContext.WorkflowTriggers.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                        .Where(t => t.Id == triggerId)
                                        .ExecuteUpdateAsync(s => s.SetProperty(t => t.FireCount, t => t.FireCount + 1)
                                                                  .SetProperty(t => t.LastTriggeredAt, now), cancellationToken);
    }

    /// <summary>
    /// Forgets one event, so it is handled again (its run could not be started).
    /// </summary>
    public async Task RemoveEventAsync(Guid triggerId, string key, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId && f.Key == key).ExecuteDeleteAsync(CancellationToken.None);
    }

    /// <summary>
    /// How many runs the trigger started in the last minute.
    /// </summary>
    public async Task<int> RunsInLastMinuteAsync(Guid triggerId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var since = timeProvider.GetUtcNow().UtcDateTime.AddMinutes(-1);

        return await dbContext.WorkflowTriggerFirings.CountAsync(f => f.TriggerId == triggerId && f.FiredAt > since && f.RunId != null, cancellationToken);
    }

    /// <summary>
    /// How many runs the trigger started are pending or running.
    /// </summary>
    public async Task<int> ActiveRunsAsync(Guid triggerId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        return await dbContext.WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                           .CountAsync(r => r.TriggerId == triggerId && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running), cancellationToken);
    }

    /// <summary>
    /// Deletes the events not seen for <paramref name="retention"/>.
    /// </summary>
    public async Task<int> PruneAsync(TimeSpan retention, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var before = timeProvider.GetUtcNow().UtcDateTime - retention;

        return await dbContext.WorkflowTriggerFirings.Where(f => f.SeenAt < before).ExecuteDeleteAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ForgetEventsAsync(Guid triggerId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        await dbContext.WorkflowTriggerFirings.Where(f => f.TriggerId == triggerId).ExecuteDeleteAsync(cancellationToken);
    }
}

/// <summary>
/// What a check changes of a trigger's state.
/// </summary>
public sealed class TriggerStateChange
{
    /// <summary>Sets the time it last looked.</summary>
    public bool Checked { get; init; } = true;

    /// <summary>What went wrong; null when nothing did.</summary>
    public string Error { get; init; }

    /// <summary>Clears the last error when nothing went wrong.</summary>
    public bool ClearError { get; init; } = true;

    /// <summary>Whether <see cref="Watermark"/> is written.</summary>
    public bool SetWatermark { get; init; }

    /// <summary>The watermark.</summary>
    public string Watermark { get; init; }

    /// <summary>Whether <see cref="RuntimeState"/> is written.</summary>
    public bool SetRuntimeState { get; init; }

    /// <summary>The state of the kind, as JSON.</summary>
    public string RuntimeState { get; init; }
}
