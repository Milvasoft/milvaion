using Cronos;
using Milvasoft.BulkExtensions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.TriggerWorkflow;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Messaging;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Application.Interfaces.Workflows;
using Fulow.Application.Dtos.AlertingDtos;
using Fulow.Application.Execution;
using Fulow.Application.Utils.Scheduling;
using Fulow.Application.Workflows;
using Fulow.Infrastructure.BackgroundServices.Base;
using Fulow.Infrastructure.Persistence;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Infrastructure.Services.Workflows;
using Fulow.Infrastructure.Services.Redis;
using Fulow.Infrastructure.Telemetry;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Fulow.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.BackgroundServices;

/// <content>
/// Claiming runs, releasing them and marking forgotten ones.
/// </content>
public partial class WorkflowEngineService
{
    /// <summary>
    /// Marks the runs that nobody looked at for a sweep interval, and the runs of instances whose claim expired.
    /// </summary>
    private async Task SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = _serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var now = DateTime.UtcNow;
        var staleBefore = now.AddSeconds(-Math.Max(1, _options.SweepIntervalSeconds));

        // Rows are locked in the order of their ids, like every writer of several runs.
        var marked = await dbContext.Database.ExecuteSqlAsync($"""
            UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
            FROM (SELECT "Id" FROM "WorkflowRuns"
                  WHERE "Status" IN (0, 1) AND "NextEvaluationAt" IS NULL
                    AND ("Status" = 1 OR "ScheduledAt" IS NULL OR "ScheduledAt" <= {now})
                    AND (("ClaimExpiresAt" IS NOT NULL AND "ClaimExpiresAt" < {now}) OR ("ClaimedBy" IS NULL AND ("EvaluatedAt" IS NULL OR "EvaluatedAt" < {staleBefore})))
                  ORDER BY "Id"
                  FOR NO KEY UPDATE) due
            WHERE r."Id" = due."Id"
            """, cancellationToken);

        if (marked > 0)
            _logger.Debug("Workflow engine sweep marked {Count} runs", marked);
    }

    /// <summary>
    /// Claims runs that wait for the engine. A run another instance holds is skipped, not waited for.
    /// </summary>
    private async Task<List<Guid>> ClaimRunsAsync(FulowDbContext dbContext, DateTime now, CancellationToken cancellationToken)
    {
        var expires = now.AddSeconds(Math.Max(5, _options.ClaimSeconds));
        var batch = Math.Max(1, _options.BatchSize);

        return await dbContext.Database.SqlQuery<Guid>($"""
            UPDATE "WorkflowRuns" r SET "ClaimedBy" = {_instanceId}, "ClaimExpiresAt" = {expires}, "NextEvaluationAt" = NULL
            FROM (SELECT "Id" FROM "WorkflowRuns"
                  WHERE "NextEvaluationAt" <= {now} AND "Status" IN (0, 1) AND ("ClaimExpiresAt" IS NULL OR "ClaimExpiresAt" < {now})
                  ORDER BY "NextEvaluationAt"
                  LIMIT {batch}
                  FOR UPDATE SKIP LOCKED) due
            WHERE r."Id" = due."Id"
            RETURNING r."Id" AS "Value"
            """).ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Gives claimed runs back, with when they are due again. A run whose claim this instance lost is left alone.
    /// </summary>
    private async Task ReleaseRunsAsync(FulowDbContext dbContext, Dictionary<Guid, DateTime?> wakes, List<Guid> finishedWorkflowIds, CancellationToken cancellationToken, List<Guid> endedRunIds = null)
    {
        var now = DateTime.UtcNow;

        if (wakes.Count > 0)
        {
            var ids = wakes.Keys.ToArray();
            var times = wakes.Values.ToArray();

            // An event that came while the run was claimed set NextEvaluationAt again; it is kept unless the run is due earlier.
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r
                SET "ClaimedBy" = NULL, "ClaimExpiresAt" = NULL, "EvaluatedAt" = {now},
                    "NextEvaluationAt" = CASE WHEN r."Status" NOT IN (0, 1) THEN NULL WHEN r."NextEvaluationAt" IS NULL THEN w.wake WHEN w.wake IS NULL THEN r."NextEvaluationAt" ELSE LEAST(r."NextEvaluationAt", w.wake) END
                FROM (SELECT l."Id" AS id, u.wake
                      FROM "WorkflowRuns" l JOIN unnest({ids}, {times}) AS u(id, wake) ON l."Id" = u.id
                      WHERE l."ClaimedBy" = {_instanceId}
                      ORDER BY l."Id"
                      FOR NO KEY UPDATE OF l) w
                WHERE r."Id" = w.id AND r."ClaimedBy" = {_instanceId}
                """, cancellationToken);
        }

        // Runs started by steps of runs that ended: they are cancelled.
        var ended = (endedRunIds ?? []).Distinct().Select(id => (Guid?)id).ToArray();

        if (ended.Length > 0)
        {
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
                FROM (SELECT "Id" FROM "WorkflowRuns" WHERE "ParentRunId" = ANY({ended}) AND "Status" IN (0, 1) ORDER BY "Id" FOR NO KEY UPDATE) c
                WHERE r."Id" = c."Id"
                """, cancellationToken);
        }

        // Runs that wait for another run of their workflow to finish (overlap policy Queue).
        var workflowIds = finishedWorkflowIds.Distinct().ToArray();

        if (workflowIds.Length > 0)
        {
            await dbContext.Database.ExecuteSqlAsync($"""
                UPDATE "WorkflowRuns" r SET "NextEvaluationAt" = {now}
                FROM (SELECT "Id" FROM "WorkflowRuns"
                      WHERE "WorkflowId" = ANY({workflowIds}) AND "Status" = 0 AND "NextEvaluationAt" IS NULL AND ("ScheduledAt" IS NULL OR "ScheduledAt" <= {now})
                      ORDER BY "Id"
                      FOR NO KEY UPDATE) q
                WHERE r."Id" = q."Id"
                """, cancellationToken);
        }
    }

    /// <summary>
    /// Locks the claimed runs for the transaction and returns those whose claim this instance does not hold any more.
    /// </summary>
    private async Task<HashSet<Guid>> GetLostClaimsAsync(FulowDbContext dbContext, List<WorkflowRun> runs, CancellationToken cancellationToken)
    {
        var ids = runs.Select(r => r.Id).ToArray();

        var held = await dbContext.Database.SqlQuery<Guid>($"""SELECT "Id" AS "Value" FROM "WorkflowRuns" WHERE "Id" = ANY({ids}) AND "ClaimedBy" = {_instanceId} ORDER BY "Id" FOR NO KEY UPDATE""").ToListAsync(cancellationToken);

        var lost = ids.Except(held).ToHashSet();

        if (lost.Count > 0)
            _logger.Warning("Workflow engine {InstanceId} lost the claim of {Count} runs during a pass. Their changes are dropped.", _instanceId, lost.Count);

        return lost;
    }

    /// <summary>
    /// Runs started in this pass that would go over the limit of their workflow, counted under a lock of the workflow.
    /// </summary>
    private static async Task<HashSet<Guid>> GateStartsAsync(FulowDbContext dbContext, IEnumerable<WorkflowRun> runs, Dictionary<Guid, RunPass> passes, CancellationToken cancellationToken)
    {
        var gated = new HashSet<Guid>();

        // Workflows in the order of their ids: two passes that start runs of the same workflows take their locks in one order.
        // A keyed workflow is counted per key value (P6): a key only competes with runs of the same key.
        foreach (var group in runs.Where(r => passes.GetValueOrDefault(r.Id)?.Started == true && r.Status == WorkflowStatus.Running && !IsBodyRun(r)).GroupBy(r => (r.WorkflowId, Key: KeyedValue(r))).OrderBy(g => g.Key.WorkflowId).ThenBy(g => g.Key.Key, StringComparer.Ordinal))
        {
            // CancelInProgress made room by cancelling older runs of the key in this pass already.
            if (WorkflowOverlap.GetLimit(group.First().Workflow) is not int limit || group.First().Workflow.OverlapPolicy == WorkflowOverlapPolicy.CancelInProgress)
                continue;

            var starting = group.Select(r => r.Id).ToArray();
            var workflowId = group.Key.WorkflowId;
            var keyValue = group.Key.Key;
            var key = keyValue == null ? workflowId.ToString() : $"{workflowId}:{keyValue}";

            await dbContext.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", cancellationToken);

            var running = keyValue == null
                ? await dbContext.Database.SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM "WorkflowRuns" WHERE "WorkflowId" = {workflowId} AND "Status" = 1 AND "Id" <> ALL({starting}) AND NOT ("ParentRunId" IS NOT NULL AND "TestDefinition" IS NOT NULL)""").SingleAsync(cancellationToken)
                : await dbContext.Database.SqlQuery<int>($"""SELECT COUNT(*)::int AS "Value" FROM "WorkflowRuns" WHERE "WorkflowId" = {workflowId} AND "ConcurrencyKey" = {keyValue} AND "Status" = 1 AND "Id" <> ALL({starting}) AND NOT ("ParentRunId" IS NOT NULL AND "TestDefinition" IS NOT NULL)""").SingleAsync(cancellationToken);

            foreach (var run in group.OrderBy(r => r.ScheduledAt ?? r.CreatedAt).ThenBy(r => r.Id).Skip(Math.Max(0, limit - running)))
                gated.Add(run.Id);
        }

        return gated;

        static string KeyedValue(WorkflowRun run) => string.IsNullOrWhiteSpace(run.Workflow?.ConcurrencyKey) ? null : run.ConcurrencyKey;
    }

    /// <summary>
    /// Whether the run runs the steps a ForEach or TryCatch holds: part of the run that started it, so it does not count
    /// against the limits of the workflow.
    /// </summary>
    internal static bool IsBodyRun(WorkflowRun run) => run.ParentRunId != null && run.TestDefinition != null;
}
