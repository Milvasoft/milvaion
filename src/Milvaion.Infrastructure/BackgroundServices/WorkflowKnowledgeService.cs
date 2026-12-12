using Milvaion.Infrastructure.Services.Workflows;
using Milvaion.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Knowledge;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Runs the knowledge nodes of workflows. The engine starts a knowledge node, stores its request and records it as
/// running with <see cref="WorkflowStepRun.WakeAt"/> set; this service claims such step runs, calls the embedding model
/// outside the engine pass, and records the outcome.
/// </summary>
public class WorkflowKnowledgeService(IServiceProvider serviceProvider, IOptions<WorkflowEngineOptions> options, ILoggerFactory loggerFactory) : BackgroundService
{
    /// <summary>How many times a passing failure is tried again before the node fails.</summary>
    public const int MaxTransientAttempts = 5;

    private const int _nodesAtOnce = 5;

    private static readonly TimeSpan _claimLength = TimeSpan.FromMinutes(15);

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkflowKnowledgeService>();
    private readonly WorkflowEngineOptions _options = options.Value;
    private readonly string _instanceId = $"knowledge-{Environment.MachineName}-{Guid.CreateVersion7():N}";

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = 0;

            try
            {
                worked = await RunPassAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error(ex, "Knowledge node pass failed");
            }

            try
            {
                if (worked == 0)
                    await (serviceProvider.GetService<WorkflowNodeWake>() is { } wake
                        ? wake.WaitAsync(WorkflowNodeType.Knowledge, TimeSpan.FromSeconds(2), stoppingToken)
                        : Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken));
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Claims the knowledge nodes that are due and runs them.
    /// </summary>
    /// <returns>How many it ran.</returns>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        List<Guid> claimed;

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
            var now = DateTime.UtcNow;
            var expires = now.Add(_claimLength);

            claimed = await dbContext.Database.SqlQuery<Guid>($"""
                UPDATE "WorkflowStepRuns" s SET "ClaimedBy" = {_instanceId}, "ClaimExpiresAt" = {expires}
                FROM (SELECT "Id" FROM "WorkflowStepRuns"
                      WHERE "NodeType" = {(int)WorkflowNodeType.Knowledge} AND "Iteration" = 0 AND "Status" = {(int)WorkflowStepStatus.Running}
                        AND "WakeAt" <= {now} AND ("ClaimExpiresAt" IS NULL OR "ClaimExpiresAt" < {now})
                      ORDER BY "WakeAt"
                      LIMIT {_nodesAtOnce}
                      FOR UPDATE SKIP LOCKED) due
                WHERE s."Id" = due."Id"
                RETURNING s."Id" AS "Value"
                """).ToListAsync(cancellationToken);
        }

        await Task.WhenAll(claimed.Select(id => RunAsync(id, cancellationToken)));

        return claimed.Count;
    }

    private async Task RunAsync(Guid stepRunId, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var payloads = scope.ServiceProvider.GetService<IWorkflowPayloadStore>();

        try
        {
            var head = await dbContext.WorkflowStepRuns.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stepRunId, cancellationToken);

            if (head == null || head.Status != WorkflowStepStatus.Running || head.ClaimedBy != _instanceId)
                return;

            var run = await dbContext.WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == head.RunId, cancellationToken);

            if (run == null || run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
            {
                await ReleaseAsync(dbContext, stepRunId, null, cancellationToken);
                return;
            }

            var input = head.Input;

            if (payloads != null && head.InputRef != null)
                input = (await payloads.LoadAsync([head.InputRef], cancellationToken)).GetValueOrDefault(head.InputRef);

            var context = new AiCallContext
            {
                Source = AiUsageSource.Knowledge,
                WorkflowId = run.WorkflowId,
                WorkflowRunId = run.Id,
                WorkflowStepId = head.StepId,
                TimeoutSeconds = 120,
            };

            var result = await scope.ServiceProvider.GetRequiredService<IKnowledgeService>()
                                    .ExecuteNodeAsync(run.ProjectId, WorkflowKnowledgeNodes.Read(input), context, cancellationToken);

            await EndAsync(scope.ServiceProvider, dbContext, payloads, head, result, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Another instance takes it when the claim expires.
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Knowledge node of step run {StepRunId} failed; it is tried again", stepRunId);

            await ReleaseAsync(dbContext, stepRunId, DateTime.UtcNow.AddSeconds(30), CancellationToken.None);
        }
    }

    private async Task EndAsync(IServiceProvider services, MilvaionDbContext dbContext, IWorkflowPayloadStore payloads, WorkflowStepRun head, KnowledgeNodeResult result, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        if (result.Error != null && result.Transient && head.Attempt + 1 < MaxTransientAttempts)
        {
            var backoff = TimeSpan.FromSeconds(Math.Min(600, 10 * Math.Pow(2, head.Attempt)));

            await dbContext.WorkflowStepRuns.Where(s => s.Id == head.Id && s.ClaimedBy == _instanceId)
                                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Attempt, head.Attempt + 1)
                                                                      .SetProperty(r => r.WakeAt, (DateTime?)now.Add(backoff))
                                                                      .SetProperty(r => r.ClaimedBy, (string)null)
                                                                      .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null), cancellationToken);

            _logger.Warning("Knowledge node of step run {StepRunId} failed for now ({Error}); tried again in {Seconds} s", head.Id, result.Error, backoff.TotalSeconds);

            return;
        }

        var completed = result.Error == null;
        var output = completed ? result.Result : null;
        string payloadRef = null;

        if (payloads != null && IWorkflowPayloadStore.IsLarge(output))
        {
            payloadRef = await payloads.SaveAsync(head.ProjectId, head.RunId, output, cancellationToken);
            output = null;
        }

        var error = result.Error is { Length: > 2000 } tooLong ? tooLong[..2000] : result.Error;

        var ended = await dbContext.WorkflowStepRuns.Where(s => s.Id == head.Id && s.Status == WorkflowStepStatus.Running)
                                                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, completed ? WorkflowStepStatus.Completed : WorkflowStepStatus.Failed)
                                                                              .SetProperty(r => r.Port, completed ? WorkflowRunPlanner.SuccessPort : WorkflowRunPlanner.ErrorPort)
                                                                              .SetProperty(r => r.Output, output)
                                                                              .SetProperty(r => r.PayloadRef, payloadRef)
                                                                              .SetProperty(r => r.Error, error)
                                                                              .SetProperty(r => r.EndedAt, (DateTime?)now)
                                                                              .SetProperty(r => r.WakeAt, (DateTime?)null)
                                                                              .SetProperty(r => r.ClaimedBy, (string)null)
                                                                              .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null)
                                                                              .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        if (ended > 0 && services.GetService<IWorkflowEngineSignal>() is { } signal)
            await signal.RunChangedAsync(head.RunId, CancellationToken.None);
    }

    private async Task ReleaseAsync(MilvaionDbContext dbContext, Guid stepRunId, DateTime? wakeAt, CancellationToken cancellationToken)
        => await dbContext.WorkflowStepRuns.Where(s => s.Id == stepRunId && s.ClaimedBy == _instanceId)
                                           .ExecuteUpdateAsync(s => s.SetProperty(r => r.WakeAt, wakeAt)
                                                                     .SetProperty(r => r.ClaimedBy, (string)null)
                                                                     .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null), cancellationToken);
}
