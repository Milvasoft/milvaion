using Milvaion.Infrastructure.Services.Workflows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Runs the Agent nodes of workflows. The engine starts an Agent node and records it as running with
/// <see cref="WorkflowStepRun.WakeAt"/> set; this service claims such step runs, lets <see cref="IAgentRunner"/> go on
/// with them, stores every iteration before it asks for the next one, and records the outcome.
/// </summary>
/// <remarks>
/// A claim (<see cref="WorkflowStepRun.ClaimedBy"/>) keeps an agent with one instance. An agent that waits for approvals
/// sleeps until a decision wakes it; one that waits for jobs or workflows it started is looked at again every few seconds,
/// and at once when a workflow it started ends.
/// </remarks>
public class WorkflowAgentService(IServiceProvider serviceProvider, IOptions<WorkflowEngineOptions> options, ILoggerFactory loggerFactory, IAgentRunner runner = null) : BackgroundService
{
    /// <summary>How long an agent waiting for jobs or workflows sleeps before it is looked at again.</summary>
    public static readonly TimeSpan WorkPollInterval = TimeSpan.FromSeconds(5);

    /// <summary>How many times a transient failure is tried again before the node fails.</summary>
    public const int MaxTransientAttempts = 5;

    private const int _agentsAtOnce = 5;

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkflowAgentService>();
    private readonly WorkflowEngineOptions _options = options.Value;
    private readonly string _instanceId = $"agents-{Environment.MachineName}-{Guid.CreateVersion7():N}";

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
                _logger.Error(ex, "Agent pass failed");
            }

            try
            {
                if (worked == 0)
                    await (serviceProvider.GetService<WorkflowNodeWake>() is { } wake
                        ? wake.WaitAsync(WorkflowNodeType.Agent, TimeSpan.FromSeconds(Math.Max(1, _options.PollingIntervalSeconds)), stoppingToken)
                        : Task.Delay(TimeSpan.FromSeconds(Math.Max(1, _options.PollingIntervalSeconds)), stoppingToken));
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Claims the agents that are due and goes on with them.
    /// </summary>
    /// <returns>How many it went on with.</returns>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        var agentRunner = runner ?? serviceProvider.GetRequiredService<IAgentRunner>();
        List<Guid> claimed;

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
            var now = DateTime.UtcNow;
            var expires = now.Add(ClaimLength());

            claimed = await dbContext.Database.SqlQuery<Guid>($"""
                UPDATE "WorkflowStepRuns" s SET "ClaimedBy" = {_instanceId}, "ClaimExpiresAt" = {expires}
                FROM (SELECT "Id" FROM "WorkflowStepRuns"
                      WHERE "NodeType" = {(int)WorkflowNodeType.Agent} AND "Iteration" = 0 AND "Status" = {(int)WorkflowStepStatus.Running}
                        AND "WakeAt" <= {now} AND ("ClaimExpiresAt" IS NULL OR "ClaimExpiresAt" < {now})
                      ORDER BY "WakeAt"
                      LIMIT {_agentsAtOnce}
                      FOR UPDATE SKIP LOCKED) due
                WHERE s."Id" = due."Id"
                RETURNING s."Id" AS "Value"
                """).ToListAsync(cancellationToken);
        }

        await Task.WhenAll(claimed.Select(id => DriveAsync(agentRunner, id, cancellationToken)));

        return claimed.Count;
    }

    private TimeSpan ClaimLength()
    {
        var modelTimeout = serviceProvider.GetService<IOptions<AgentOptions>>()?.Value.ModelTimeoutSeconds ?? 300;

        return TimeSpan.FromSeconds(Math.Max(_options.ClaimSeconds, modelTimeout + 60));
    }

    private async Task DriveAsync(IAgentRunner agentRunner, Guid headId, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var payloads = scope.ServiceProvider.GetService<IWorkflowPayloadStore>();

        try
        {
            var head = await dbContext.WorkflowStepRuns.AsNoTracking().FirstOrDefaultAsync(s => s.Id == headId, cancellationToken);

            if (head == null || head.Status != WorkflowStepStatus.Running || head.ClaimedBy != _instanceId)
                return;

            var run = await dbContext.WorkflowRuns.AsNoTracking().Include(r => r.Workflow).FirstOrDefaultAsync(r => r.Id == head.RunId, cancellationToken);

            if (run == null || run.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))
            {
                await ReleaseAsync(dbContext, headId, null, cancellationToken);
                return;
            }

            var config = WorkflowEngineService.ResolveRunDefinition(run).Steps.GetValueOrDefault(head.StepId) is { } step ? WorkflowAgents.TryReadConfig(step.Config) : null;
            var rows = await dbContext.WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == head.RunId && s.StepId == head.StepId && s.Iteration > 0).OrderBy(s => s.Iteration).ToListAsync(cancellationToken);

            if (payloads != null && (head.InputRef != null || rows.Exists(r => r.PayloadRef != null)))
            {
                var loaded = await payloads.LoadAsync(rows.Select(r => r.PayloadRef).Append(head.InputRef).Where(r => r != null), cancellationToken);

                foreach (var row in rows.Where(r => r.PayloadRef != null))
                    row.Output = loaded.GetValueOrDefault(row.PayloadRef);

                if (head.InputRef != null)
                    head.Input = loaded.GetValueOrDefault(head.InputRef);
            }

            var decisions = await dbContext.WorkflowAgentDecisions.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                           .Where(d => d.StepRunId == head.Id)
                                           .Select(d => new AgentDecision(d.Index, d.Hash, d.Approve, d.DecidedBy))
                                           .ToListAsync(cancellationToken);

            var agentRun = new AgentRun
            {
                ProjectId = run.ProjectId,
                WorkflowId = run.WorkflowId,
                WorkflowRunId = run.Id,
                WorkflowStepId = head.StepId,
                StepRunId = head.Id,
                IsTest = run.IsTest,
                Config = config,
                Input = head.Input,
                Iterations = [.. rows.Select(r => WorkflowAgents.ReadIteration(r.Output)).Where(i => i != null)],
                Decisions = decisions,
            };

            AgentOutcome outcome = null;

            await foreach (var update in agentRunner.RunAsync(agentRun, cancellationToken))
            {
                if (update.Iteration != null)
                    await StoreIterationAsync(dbContext, payloads, head, update.Iteration, cancellationToken);

                outcome = update.Outcome ?? outcome;
            }

            await EndAsync(scope.ServiceProvider, dbContext, payloads, head, outcome ?? new AgentOutcome { Status = AgentOutcomeStatus.Failed, Error = "The agent stopped without an outcome.", IsTransient = true }, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Another instance takes it when the claim expires.
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Agent of step run {StepRunId} failed; it is tried again", headId);

            await ReleaseAsync(dbContext, headId, DateTime.UtcNow.AddSeconds(30), CancellationToken.None);
        }
    }

    /// <summary>
    /// Stores an iteration before the next one is asked for, and keeps the claim.
    /// </summary>
    private async Task StoreIterationAsync(MilvaionDbContext dbContext, IWorkflowPayloadStore payloads, WorkflowStepRun head, AgentIteration iteration, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var output = WorkflowAgents.Serialize(iteration);
        var status = WorkflowAgents.StatusOf(iteration);
        string payloadRef = null;

        if (payloads != null && IWorkflowPayloadStore.IsLarge(output))
        {
            payloadRef = await payloads.SaveAsync(head.ProjectId, head.RunId, output, cancellationToken);
            output = null;
        }

        var number = iteration.Index + 1;
        DateTime? endedAt = status is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed ? now : null;

        var updated = await dbContext.WorkflowStepRuns.Where(s => s.RunId == head.RunId && s.StepId == head.StepId && s.Iteration == number)
                                                      .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, status)
                                                                                .SetProperty(r => r.Output, output)
                                                                                .SetProperty(r => r.PayloadRef, payloadRef)
                                                                                .SetProperty(r => r.EndedAt, endedAt)
                                                                                .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        if (updated == 0)
        {
            dbContext.WorkflowStepRuns.Add(new WorkflowStepRun
            {
                Id = Guid.CreateVersion7(),
                ProjectId = head.ProjectId,
                RunId = head.RunId,
                StepId = head.StepId,
                StepKey = head.StepKey,
                NodeType = WorkflowNodeType.Agent,
                Iteration = number,
                Status = status,
                Output = output,
                PayloadRef = payloadRef,
                StartedAt = now,
                EndedAt = endedAt,
                CreationDate = now,
                UpdatedAt = now,
            });

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();
        }

        var expires = DateTime.UtcNow.Add(ClaimLength());

        await dbContext.WorkflowStepRuns.Where(s => s.Id == head.Id && s.ClaimedBy == _instanceId)
                                        .ExecuteUpdateAsync(s => s.SetProperty(r => r.ClaimExpiresAt, (DateTime?)expires), cancellationToken);
    }

    private async Task EndAsync(IServiceProvider services, MilvaionDbContext dbContext, IWorkflowPayloadStore payloads, WorkflowStepRun head, AgentOutcome outcome, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        switch (outcome.Status)
        {
            case AgentOutcomeStatus.Waiting:
                // Approvals: until a decision wakes it. Jobs and workflows: looked at again shortly.
                await ReleaseAsync(dbContext, head.Id, outcome.Work.Count > 0 ? now.Add(WorkPollInterval) : null, cancellationToken);
                return;

            case AgentOutcomeStatus.Failed when outcome.IsTransient && head.Attempt + 1 < MaxTransientAttempts:
                var backoff = TimeSpan.FromSeconds(Math.Min(600, 10 * Math.Pow(2, head.Attempt)));

                await dbContext.WorkflowStepRuns.Where(s => s.Id == head.Id && s.ClaimedBy == _instanceId)
                                                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Attempt, head.Attempt + 1)
                                                                          .SetProperty(r => r.WakeAt, (DateTime?)now.Add(backoff))
                                                                          .SetProperty(r => r.ClaimedBy, (string)null)
                                                                          .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null), cancellationToken);

                _logger.Warning("Agent of step run {StepRunId} failed for now ({Error}); tried again in {Seconds} s", head.Id, outcome.Error, backoff.TotalSeconds);
                return;
        }

        var completed = outcome.Status == AgentOutcomeStatus.Completed;
        var output = completed ? WorkflowAgents.ResultOf(outcome.Text) : null;
        string payloadRef = null;

        if (payloads != null && IWorkflowPayloadStore.IsLarge(output))
        {
            payloadRef = await payloads.SaveAsync(head.ProjectId, head.RunId, output, cancellationToken);
            output = null;
        }

        var error = completed ? null : outcome.Error ?? "The agent failed.";

        var ended = await dbContext.WorkflowStepRuns.Where(s => s.Id == head.Id && s.Status == WorkflowStepStatus.Running)
                                                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, completed ? WorkflowStepStatus.Completed : WorkflowStepStatus.Failed)
                                                                              .SetProperty(r => r.Port, completed ? WorkflowRunPlanner.SuccessPort : WorkflowRunPlanner.ErrorPort)
                                                                              .SetProperty(r => r.Output, output)
                                                                              .SetProperty(r => r.PayloadRef, payloadRef)
                                                                              .SetProperty(r => r.Error, error != null && error.Length > 2000 ? error[..2000] : error)
                                                                              .SetProperty(r => r.EndedAt, (DateTime?)now)
                                                                              .SetProperty(r => r.WakeAt, (DateTime?)null)
                                                                              .SetProperty(r => r.ClaimedBy, (string)null)
                                                                              .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null)
                                                                              .SetProperty(r => r.UpdatedAt, now), cancellationToken);

        if (ended > 0 && services.GetService<IWorkflowEngineSignal>() is { } signal)
            await signal.RunChangedAsync(head.RunId, CancellationToken.None);
    }

    private async Task ReleaseAsync(MilvaionDbContext dbContext, Guid headId, DateTime? wakeAt, CancellationToken cancellationToken)
        => await dbContext.WorkflowStepRuns.Where(s => s.Id == headId && s.ClaimedBy == _instanceId)
                                           .ExecuteUpdateAsync(s => s.SetProperty(r => r.WakeAt, wakeAt)
                                                                     .SetProperty(r => r.ClaimedBy, (string)null)
                                                                     .SetProperty(r => r.ClaimExpiresAt, (DateTime?)null), cancellationToken);
}
