using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Execution;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Keeps the durable state of occurrences in PostgreSQL. Every change of a state happens under its row lock, so the status
/// tracker, the event endpoint and the resume service of several API instances never undo each other.
/// </summary>
public sealed class DurableExecutionService(IServiceScopeFactory scopeFactory, IJobPublisher publisher, ILoggerFactory loggerFactory) : IDurableExecution
{
    private static readonly JsonSerializerOptions _jobJson = new() { PropertyNameCaseInsensitive = true };

    /// <summary>
    /// A resume whose message could not be sent is tried again this much later.
    /// </summary>
    internal static readonly TimeSpan PublishRetryDelay = TimeSpan.FromSeconds(30);

    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly IJobPublisher _publisher = publisher;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<DurableExecutionService>();

    /// <inheritdoc/>
    public async Task<IReadOnlySet<JobStatusUpdateMessage>> RecordAsync(IReadOnlyList<JobStatusUpdateMessage> messages, CancellationToken cancellationToken)
    {
        var stale = new HashSet<JobStatusUpdateMessage>(ReferenceEqualityComparer.Instance);

        if (messages.Count == 0)
            return stale;

        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var ids = messages.Select(m => m.OccurrenceId).Distinct().ToArray();
        var reportsDurable = messages.Any(m => m.Durable != null);

        // Most batches have nothing durable: one look at the primary key decides that.
        if (!reportsDurable && !await db.DurableStates.IgnoreQueryFilters().AnyAsync(s => ids.Contains(s.OccurrenceId), cancellationToken))
            return stale;

        return await InTransactionAsync(db, async ct =>
        {
            // A retry starts over: the updates of a failed attempt are not left out.
            stale.Clear();

            var now = DateTime.UtcNow;

            var states = await LockAsync(db, ids, ct);
            var checkpoints = states.Values.ToDictionary(s => s.OccurrenceId, DurableRules.Read);
            var changed = new HashSet<Guid>();
            var waits = new List<(DurableState State, Milvasoft.Milvaion.Sdk.Domain.JsonModels.DurableCheckpoint Wait)>();

            // Occurrences that report their first checkpoint get a state; it needs their project.
            var newIds = messages.Where(m => m.Durable != null && !states.ContainsKey(m.OccurrenceId)).Select(m => m.OccurrenceId).Distinct().ToList();
            var projects = newIds.Count == 0
                ? []
                : await db.JobOccurrences.IgnoreQueryFilters().Where(o => newIds.Contains(o.Id)).Select(o => new { o.Id, o.ProjectId }).ToDictionaryAsync(o => o.Id, o => o.ProjectId, ct);

            foreach (var message in messages)
            {
                states.TryGetValue(message.OccurrenceId, out var state);

                var attempt = message.Attempt ?? 0;

                if (state != null && attempt < state.Attempt)
                    continue;

                // A new attempt of a workflow step runs from the start.
                if (state != null && attempt > state.Attempt)
                {
                    DurableRules.Reset(state, attempt, now);
                    checkpoints[state.OccurrenceId] = [];
                    changed.Add(state.OccurrenceId);
                }

                switch (DurableRules.Judge(state, message))
                {
                    case DurableRules.Verdict.Stale:
                        stale.Add(message);
                        continue;

                    case DurableRules.Verdict.OldWorker:
                        _logger.Warning("Occurrence {OccurrenceId} was resumed on a worker without durable execution ({InstanceId}); it fails", message.OccurrenceId, message.InstanceId);
                        DurableRules.FailAsOldWorker(message, now);
                        continue;
                }

                if (message.Durable == null)
                    continue;

                if (message.Durable.Version > Milvasoft.Milvaion.Sdk.Domain.JsonModels.DurableProtocol.Version)
                {
                    _logger.Warning("Occurrence {OccurrenceId} reported durable protocol version {Version}, this API knows {Known}; the report is ignored", message.OccurrenceId, message.Durable.Version, Milvasoft.Milvaion.Sdk.Domain.JsonModels.DurableProtocol.Version);
                    continue;
                }

                if (state == null)
                {
                    if (!projects.TryGetValue(message.OccurrenceId, out var projectId))
                        continue;

                    state = new DurableState
                    {
                        OccurrenceId = message.OccurrenceId,
                        ProjectId = projectId,
                        Attempt = attempt,
                        CreatedAt = now,
                        UpdatedAt = now,
                    };

                    db.DurableStates.Add(state);
                    states[state.OccurrenceId] = state;
                    checkpoints[state.OccurrenceId] = [];
                }

                var list = checkpoints[state.OccurrenceId];

                if (DurableRules.Merge(list, message.Durable.Checkpoints))
                    changed.Add(state.OccurrenceId);

                if (message.Status != JobOccurrenceStatus.Suspended)
                    continue;

                if (message.Durable.Job != null)
                    state.Job = message.Durable.Job.ToJsonString();

                if (string.IsNullOrEmpty(state.Job))
                {
                    DurableRules.Fail(message, DurableRules.NoJobError, now);
                    continue;
                }

                var wait = DurableRules.Suspend(state, list, message.Durable, message.Resume ?? 0, now);

                if (wait != null)
                    waits.Add((state, wait));

                changed.Add(state.OccurrenceId);
            }

            // Events that arrived while the workers were reporting their waits.
            foreach (var (state, wait) in waits)
            {
                var since = DurableRules.EventsSince(checkpoints[state.OccurrenceId], wait);
                var correlation = state.WaitCorrelation;

                var received = await db.DurableEvents.IgnoreQueryFilters()
                                       .Where(e => e.ProjectId == state.ProjectId && e.Name == state.WaitEvent && e.ReceivedAt >= since && (correlation == null || e.Correlation == correlation))
                                       .OrderBy(e => e.ReceivedAt)
                                       .FirstOrDefaultAsync(ct);

                if (received != null)
                    DurableRules.Deliver(state, checkpoints[state.OccurrenceId], received.Name, received.Correlation, received.Payload, now);
            }

            foreach (var id in changed)
            {
                var state = states[id];

                DurableRules.Write(state, checkpoints[id]);
                state.UpdatedAt = now;
            }

            await db.SaveChangesAsync(ct);

            return (IReadOnlySet<JobStatusUpdateMessage>)stale;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> DeliverEventAsync(int projectId, string name, string correlation, string payload, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        return await InTransactionAsync(db, async ct =>
        {
            var now = DateTime.UtcNow;

            db.DurableEvents.Add(new DurableEventRecord
            {
                Id = Guid.CreateVersion7(),
                ProjectId = projectId,
                Name = name,
                Correlation = correlation,
                Payload = payload,
                ReceivedAt = now,
            });

            var waiting = await db.DurableStates.FromSql($"""SELECT * FROM "DurableStates" WHERE "ProjectId" = {projectId} AND "WaitEvent" = {name} AND "SuspendedRun" IS NOT NULL ORDER BY "OccurrenceId" FOR UPDATE""")
                                  .IgnoreQueryFilters()
                                  .AsTracking()
                                  .ToListAsync(ct);

            var delivered = 0;

            foreach (var state in waiting)
            {
                var checkpoints = DurableRules.Read(state);

                if (!DurableRules.Deliver(state, checkpoints, name, correlation, payload, now))
                    continue;

                DurableRules.Write(state, checkpoints);
                delivered++;
            }

            await db.SaveChangesAsync(ct);

            return delivered;
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> ResumeDueAsync(int batchSize, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var resumed = new List<(Guid OccurrenceId, ScheduledJob Job, DurableState Before)>();

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            await InTransactionAsync(db, async ct =>
            {
                resumed.Clear();

                var suspended = (int)JobOccurrenceStatus.Suspended;

                var due = await db.DurableStates.FromSql($"""
                                                          SELECT s.* FROM "DurableStates" s
                                                          JOIN "JobOccurrences" o ON o."Id" = s."OccurrenceId"
                                                          WHERE s."SuspendedRun" IS NOT NULL AND s."SuspendedUntil" <= {now} AND o."Status" = {suspended}
                                                          ORDER BY s."SuspendedUntil"
                                                          LIMIT {batchSize}
                                                          FOR UPDATE OF s SKIP LOCKED
                                                          """)
                                      .IgnoreQueryFilters()
                                      .AsTracking()
                                      .ToListAsync(ct);

                if (due.Count == 0)
                    return 0;

                var ids = due.Select(s => s.OccurrenceId).ToList();
                var occurrences = await db.JobOccurrences.IgnoreQueryFilters().AsTracking().Where(o => ids.Contains(o.Id) && o.Status == JobOccurrenceStatus.Suspended).ToDictionaryAsync(o => o.Id, ct);

                foreach (var state in due)
                {
                    if (!occurrences.TryGetValue(state.OccurrenceId, out var occurrence))
                        continue;

                    var before = Copy(state);
                    var checkpoints = DurableRules.Read(state);

                    ScheduledJob job;

                    try
                    {
                        job = DurableRules.ResumeMessage(state, checkpoints, now).Deserialize<ScheduledJob>(_jobJson);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                    {
                        _logger.Error(ex, "The stored job message of suspended occurrence {OccurrenceId} cannot be read; it fails", state.OccurrenceId);

                        Move(occurrence, JobOccurrenceStatus.Failed, now);
                        occurrence.Exception = "[PERMANENT FAILURE] The stored job message of the suspended occurrence cannot be read, so it cannot be resumed.";
                        occurrence.EndTime = now;
                        state.SuspendedRun = null;
                        state.SuspendedUntil = null;
                        continue;
                    }

                    DurableRules.Write(state, checkpoints);

                    state.Resume++;
                    state.SuspendedRun = null;
                    state.SuspendedUntil = null;
                    state.WaitEvent = null;
                    state.WaitCorrelation = null;
                    state.WaitSeq = null;
                    state.UpdatedAt = now;

                    Move(occurrence, JobOccurrenceStatus.Queued, now);
                    occurrence.HoldReason = null;

                    resumed.Add((state.OccurrenceId, job, before));
                }

                await db.SaveChangesAsync(ct);

                return resumed.Count;
            }, cancellationToken);
        }

        if (resumed.Count == 0)
            return 0;

        var sent = 0;
        var failed = new List<(Guid OccurrenceId, DurableState Before)>();

        foreach (var (occurrenceId, job, before) in resumed)
        {
            try
            {
                if (await _publisher.PublishJobAsync(job, occurrenceId, cancellationToken))
                {
                    sent++;
                    continue;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warning(ex, "Could not send suspended occurrence {OccurrenceId} again", occurrenceId);
            }

            failed.Add((occurrenceId, before));
        }

        if (failed.Count > 0)
            await RestoreAsync(failed, now, cancellationToken);

        return sent;
    }

    /// <inheritdoc/>
    public async Task CancelAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        await db.DurableStates.IgnoreQueryFilters()
                .Where(s => s.OccurrenceId == occurrenceId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.SuspendedRun, (int?)null)
                                          .SetProperty(x => x.SuspendedUntil, (DateTime?)null)
                                          .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<DurableTimelineDto> GetTimelineAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // The caller checked that the occurrence is one of its project.
        var state = await db.DurableStates.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(s => s.OccurrenceId == occurrenceId, cancellationToken);

        if (state == null)
            return null;

        return new DurableTimelineDto
        {
            OccurrenceId = state.OccurrenceId,
            Attempt = state.Attempt,
            Resume = state.Resume,
            Suspended = state.SuspendedRun != null,
            SuspendedUntil = state.SuspendedUntil,
            WaitEvent = state.WaitEvent,
            WaitCorrelation = state.WaitCorrelation,
            Checkpoints = DurableRules.Read(state),
        };
    }

    /// <inheritdoc/>
    public async Task<int> CleanupEventsAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var cutoff = DateTime.UtcNow - DurableRules.EventRetention;

        return await db.DurableEvents.IgnoreQueryFilters().Where(e => e.ReceivedAt < cutoff).ExecuteDeleteAsync(cancellationToken);
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction, through the execution strategy of the context: the retrying strategy
    /// of PostgreSQL refuses a transaction started outside it. A retry starts with an empty change tracker.
    /// </summary>
    private static Task<T> InTransactionAsync<T>(MilvaionDbContext db, Func<CancellationToken, Task<T>> work, CancellationToken cancellationToken)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();

            await using var tx = await db.Database.BeginTransactionAsync(ct);

            var result = await work(ct);

            await tx.CommitAsync(ct);

            return result;
        }, cancellationToken);

    private static async Task<Dictionary<Guid, DurableState>> LockAsync(MilvaionDbContext db, Guid[] ids, CancellationToken cancellationToken)
        => await db.DurableStates.FromSql($"""SELECT * FROM "DurableStates" WHERE "OccurrenceId" = ANY({ids}) ORDER BY "OccurrenceId" FOR UPDATE""")
                   .IgnoreQueryFilters()
                   .AsTracking()
                   .ToDictionaryAsync(s => s.OccurrenceId, cancellationToken);

    /// <summary>
    /// Puts back the suspension of the occurrences whose resume could not be sent, to try again a little later.
    /// </summary>
    private async Task RestoreAsync(List<(Guid OccurrenceId, DurableState Before)> failed, DateTime now, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            await InTransactionAsync(db, async ct =>
            {
                var ids = failed.Select(f => f.OccurrenceId).ToArray();
                var states = await LockAsync(db, ids, ct);
                var occurrences = await db.JobOccurrences.IgnoreQueryFilters().AsTracking().Where(o => ids.Contains(o.Id) && o.Status == JobOccurrenceStatus.Queued).ToDictionaryAsync(o => o.Id, ct);

                foreach (var (occurrenceId, before) in failed)
                {
                    // Only what is still as this pass left it: a worker may have picked the message up after all.
                    if (!states.TryGetValue(occurrenceId, out var state) || state.Resume != before.Resume + 1 || !occurrences.TryGetValue(occurrenceId, out var occurrence))
                        continue;

                    state.Resume = before.Resume;
                    state.SuspendedRun = before.SuspendedRun;
                    state.SuspendedUntil = now + PublishRetryDelay;
                    state.WaitEvent = before.WaitEvent;
                    state.WaitCorrelation = before.WaitCorrelation;
                    state.WaitSeq = before.WaitSeq;
                    state.UpdatedAt = now;

                    Move(occurrence, JobOccurrenceStatus.Suspended, now);
                }

                await db.SaveChangesAsync(ct);

                return true;
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // They stay Queued; the zombie detector reports them if no worker reports them either.
            _logger.Error(ex, "Could not put back the suspension of {Count} occurrences whose resume was not sent", failed.Count);
        }
    }

    private static void Move(JobOccurrence occurrence, JobOccurrenceStatus status, DateTime now)
    {
        occurrence.StatusChangeLogs ??= [];
        occurrence.StatusChangeLogs.Add(new OccurrenceStatusChangeLog { Timestamp = now, From = occurrence.Status, To = status });
        occurrence.Status = status;
        occurrence.LastHeartbeat = now;
    }

    private static DurableState Copy(DurableState state) => new()
    {
        OccurrenceId = state.OccurrenceId,
        Resume = state.Resume,
        SuspendedRun = state.SuspendedRun,
        SuspendedUntil = state.SuspendedUntil,
        WaitEvent = state.WaitEvent,
        WaitCorrelation = state.WaitCorrelation,
        WaitSeq = state.WaitSeq,
    };
}
