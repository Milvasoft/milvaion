using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.WorkflowTriggers.Events;
using Fulow.Application.Interfaces.Workflows;
using Fulow.Infrastructure.Persistence.Context;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.Services.Triggers;

/// <summary>
/// Starts the runs of flow triggers when the job or workflow they watch ends. Called by the status tracker and the
/// workflow engine right after they wrote the end, so it is driven by the event, not by polling.
/// </summary>
/// <remarks>
/// <para>Each end starts at most one run per trigger: the end is recorded as an event of the trigger before the run
/// starts, so an end reported twice (or by two instances) is handled once.</para>
/// <para>A run started by a flow trigger is one deeper than the run (or the run of the job) whose end started it, and a
/// chain stops at <see cref="EventTriggerOptions.MaxFlowDepth"/>; with the rate limit of each trigger this ends cycles
/// of triggers that start each other. A workflow is never started by its own end.</para>
/// </remarks>
public sealed class FlowTriggerDispatcher(IServiceScopeFactory scopeFactory,
                                         EventTriggerFirer firer,
                                         EventTriggerStore store,
                                         IOptions<EventTriggerOptions> options,
                                         ILogger<FlowTriggerDispatcher> logger) : IFlowTriggerDispatcher
{
    private readonly int _maxDepth = Math.Max(1, options.Value.MaxFlowDepth);

    /// <inheritdoc/>
    public async Task OccurrencesEndedAsync(IReadOnlyCollection<Guid> occurrenceIds, CancellationToken cancellationToken)
    {
        if (occurrenceIds.Count == 0 || !options.Value.Enabled)
            return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

            var ids = occurrenceIds.Distinct().ToList();

            // First only which jobs are watched: almost always none, and then nothing else is read.
            var jobIds = await dbContext.JobOccurrences.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).Where(o => ids.Contains(o.Id)).Select(o => o.JobId).Distinct().ToListAsync(cancellationToken);
            var triggers = await WatchersAsync(dbContext, jobIds, cancellationToken);

            if (triggers.Count == 0)
                return;

            var watched = triggers.Select(t => t.SourceId.Value).ToHashSet();

            var occurrences = await dbContext.JobOccurrences.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                             .AsNoTracking()
                                             .Where(o => ids.Contains(o.Id) && watched.Contains(o.JobId))
                                             .Select(o => new { o.Id, o.JobId, o.JobDisplayName, o.JobName, o.Status, o.Result, o.Exception, o.StartTime, o.EndTime, o.DurationMs, o.WorkflowRunId, o.ProjectId })
                                             .ToListAsync(cancellationToken);

            var runIds = occurrences.Where(o => o.WorkflowRunId != null).Select(o => o.WorkflowRunId.Value).Distinct().ToList();
            var depths = runIds.Count == 0
                ? []
                : await dbContext.WorkflowRuns.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).Where(r => runIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.TriggerDepth, cancellationToken);

            var ends = occurrences.Where(o => FlowTriggerEvents.StateOf(o.Status) != null)
                                  .Select(o => new FlowEnd("job",
                                                           o.JobId,
                                                           o.JobDisplayName ?? o.JobName,
                                                           o.Id,
                                                           o.Status.ToString(),
                                                           FlowTriggerEvents.StateOf(o.Status),
                                                           FlowTriggerEvents.ParseResult(o.Result),
                                                           o.Exception,
                                                           o.StartTime,
                                                           o.EndTime,
                                                           o.DurationMs,
                                                           o.WorkflowRunId is Guid runId ? depths.GetValueOrDefault(runId) : 0,
                                                           o.ProjectId))
                                  .ToList();

            await DispatchAsync(triggers, ends, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Flow triggers could not handle the end of {Count} occurrences", occurrenceIds.Count);
        }
    }

    /// <inheritdoc/>
    public async Task RunsEndedAsync(IReadOnlyCollection<Guid> runIds, CancellationToken cancellationToken)
    {
        if (runIds.Count == 0 || !options.Value.Enabled)
            return;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

            var ids = runIds.Distinct().ToList();

            // A body run (the steps a ForEach or TryCatch holds, one per item) is part of the run that started it, not an
            // end of the workflow: only that run's own end counts, else a loop of N items would fire N times.
            var workflowIds = await dbContext.WorkflowRuns.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).Where(r => ids.Contains(r.Id) && !(r.ParentRunId != null && r.TestDefinition != null)).Select(r => r.WorkflowId).Distinct().ToListAsync(cancellationToken);
            var triggers = await WatchersAsync(dbContext, workflowIds, cancellationToken);

            if (triggers.Count == 0)
                return;

            var watched = triggers.Select(t => t.SourceId.Value).ToHashSet();

            var runs = await dbContext.WorkflowRuns.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                      .AsNoTracking()
                                      .Include(r => r.Workflow)
                                      .Include(r => r.StepOccurrences)
                                      .AsSplitQuery()
                                      // A test run from the editor starts nothing.
                                      .Where(r => ids.Contains(r.Id) && watched.Contains(r.WorkflowId) && !r.IsTest && !(r.ParentRunId != null && r.TestDefinition != null))
                                      .ToListAsync(cancellationToken);

            var ends = runs.Where(r => FlowTriggerEvents.StateOf(r.Status, r.Error) != null)
                           .Select(r => new FlowEnd("workflow",
                                                    r.WorkflowId,
                                                    r.Workflow?.Name,
                                                    r.Id,
                                                    r.Status.ToString(),
                                                    FlowTriggerEvents.StateOf(r.Status, r.Error),
                                                    ResultsOf(r),
                                                    r.Error,
                                                    r.StartTime,
                                                    r.EndTime,
                                                    r.DurationMs,
                                                    r.TriggerDepth,
                                                    r.ProjectId))
                           .ToList();

            await DispatchAsync(triggers, ends, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Flow triggers could not handle the end of {Count} workflow runs", runIds.Count);
        }
    }

    /// <summary>
    /// The results of the completed steps of a run that no other step follows, by step key: what the run gave.
    /// </summary>
    internal static JsonObject ResultsOf(WorkflowRun run)
    {
        var results = new JsonObject();

        if (run.Workflow == null)
            return results;

        var definition = WorkflowVersioning.GetRunDefinition(run.Workflow, run);

        if (definition?.Steps == null)
            return results;

        var sources = (definition.Edges ?? []).Select(e => e.SourceStepId).ToHashSet();

        foreach (var step in definition.Steps.Where(s => !sources.Contains(s.Id)))
        {
            var occurrence = run.StepOccurrences?.Find(o => o.WorkflowStepId == step.Id && o.StepStatus == WorkflowStepStatus.Completed);

            if (occurrence != null)
                results[step.Key] = FlowTriggerEvents.ParseResult(occurrence.Result);
        }

        return results;
    }

    private static Task<List<WorkflowTrigger>> WatchersAsync(FulowDbContext dbContext, List<Guid> sourceIds, CancellationToken cancellationToken)
    {
        var ids = sourceIds.Select(id => (Guid?)id).ToList();

        return (from t in dbContext.WorkflowTriggers.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking()
                join w in dbContext.Workflows.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]) on t.WorkflowId equals w.Id
                join p in dbContext.Projects on t.ProjectId equals p.Id
                where t.Kind == WorkflowTriggerKind.Flow && t.IsEnabled && ids.Contains(t.SourceId) && w.IsActive && p.ArchivedAt == null
                select t).ToListAsync(cancellationToken);
    }

    private async Task DispatchAsync(List<WorkflowTrigger> triggers, List<FlowEnd> ends, CancellationToken cancellationToken)
    {
        foreach (var trigger in triggers)
        {
            FlowTriggerConfig config;

            try
            {
                config = EventTriggerConfig.Read<FlowTriggerConfig>(trigger.Config);
            }
            catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
            {
                await store.SaveStateAsync(trigger.Id, null, new TriggerStateChange { Checked = false, Error = $"The settings cannot be read: {ex.Message}" }, cancellationToken);
                continue;
            }

            // A trigger fires only for ends in its own project.
            foreach (var end in ends.Where(e => e.ProjectId == trigger.ProjectId && FlowTriggerEvents.Matches(config, e)))
            {
                var refusal = FlowTriggerEvents.Refusal(end, trigger.WorkflowId, _maxDepth);

                if (refusal != null)
                {
                    logger.LogInformation("Flow trigger {TriggerId} did not start a run for {Execution}: {Reason}", trigger.Id, end.ExecutionId, refusal);
                    await store.SaveStateAsync(trigger.Id, null, new TriggerStateChange { Error = refusal }, cancellationToken);
                    continue;
                }

                var result = await firer.FireAsync(trigger, config, FlowTriggerEvents.ToEvent(end), FlowTriggerEvents.KeyOf(end), end.Depth + 1, cancellationToken);

                await store.SaveStateAsync(trigger.Id, null, new TriggerStateChange { Error = result.Error }, cancellationToken);
            }
        }
    }
}
