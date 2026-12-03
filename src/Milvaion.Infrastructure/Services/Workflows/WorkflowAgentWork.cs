using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Persistence.Context;
using Npgsql;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Workflows;

/// <summary>
/// Starts jobs and workflows for the agents of workflows. The key of a call is the id of what it starts: the occurrence
/// of the job, or the run of the workflow, so a call started again finds what the first one started.
/// </summary>
/// <remarks>
/// Agents run without a request: every query names the project of the agent's run.
/// </remarks>
public sealed class WorkflowAgentWork(IServiceScopeFactory scopeFactory) : IAgentWork
{
    /// <inheritdoc/>
    public async Task<AgentWorkDescription> DescribeAsync(AgentToolKind kind, Guid id, int projectId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        if (kind == AgentToolKind.Job)
        {
            var job = await dbContext.ScheduledJobs.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                     .Where(j => j.Id == id && j.ProjectId == projectId && j.IsActive && !j.IsExternal)
                                     .Select(j => new { j.DisplayName, j.Description })
                                     .FirstOrDefaultAsync(cancellationToken);

            return job == null ? null : new AgentWorkDescription(string.IsNullOrWhiteSpace(job.Description) ? job.DisplayName : job.Description, null);
        }

        if (kind != AgentToolKind.Workflow)
            return null;

        var workflow = await FindWorkflowAsync(dbContext, id, projectId, cancellationToken);

        if (workflow == null)
            return null;

        var definition = WorkflowVersioning.GetRunDefinition(workflow, workflow.Version);

        return new AgentWorkDescription(string.IsNullOrWhiteSpace(workflow.Description) ? workflow.Name : workflow.Description, definition?.InputSchema);
    }

    /// <inheritdoc/>
    public async Task<AgentWorkState> StartAsync(AgentWorkRequest request, CancellationToken cancellationToken = default)
    {
        var projectId = request.Run.ProjectId;

        if (await GetAsync(request.Key, projectId, cancellationToken) is { } started)
            return started;

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        try
        {
            return request.Kind switch
            {
                AgentToolKind.Job => await StartJobAsync(scope.ServiceProvider, dbContext, request, cancellationToken),
                AgentToolKind.Workflow => await StartWorkflowAsync(scope.ServiceProvider, dbContext, request, cancellationToken),
                _ => Refused("Only jobs and workflows are started here."),
            };
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Started by an earlier attempt of the same call.
            return await GetAsync(request.Key, projectId, cancellationToken) ?? Refused("It could not be started.");
        }
    }

    /// <inheritdoc/>
    public async Task<AgentWorkState> GetAsync(Guid key, int projectId, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var run = await dbContext.WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                 .AsSplitQuery()
                                 .Include(r => r.StepOccurrences)
                                 .Include(r => r.StepRuns)
                                 .Include(r => r.Workflow)
                                 .FirstOrDefaultAsync(r => r.Id == key && r.ProjectId == projectId, cancellationToken);

        if (run != null)
        {
            if (run.Status is WorkflowStatus.Pending or WorkflowStatus.Running)
                return new AgentWorkState(false, false, null);

            if (run.Status is not (WorkflowStatus.Completed or WorkflowStatus.PartiallyCompleted))
                return new AgentWorkState(true, true, run.Error ?? $"The run ended {run.Status}.");

            var payloads = scope.ServiceProvider.GetService<IWorkflowPayloadStore>();

            if (payloads != null && run.StepRuns.Exists(s => s.PayloadRef != null))
            {
                var loaded = await payloads.LoadAsync(run.StepRuns.Where(s => s.PayloadRef != null).Select(s => s.PayloadRef), cancellationToken);

                foreach (var stored in run.StepRuns.Where(s => s.PayloadRef != null))
                    stored.Output = loaded.GetValueOrDefault(stored.PayloadRef);
            }

            return new AgentWorkState(true, false, WorkflowEngineService.GetRunResults(run).ToJsonString());
        }

        var occurrence = await dbContext.JobOccurrences.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                        .Where(o => o.Id == key && o.ProjectId == projectId)
                                        .Select(o => new { o.Status, o.Result, o.Exception })
                                        .FirstOrDefaultAsync(cancellationToken);

        if (occurrence == null)
            return null;

        return occurrence.Status switch
        {
            JobOccurrenceStatus.Queued or JobOccurrenceStatus.Running => new AgentWorkState(false, false, null),
            JobOccurrenceStatus.Completed => new AgentWorkState(true, false, occurrence.Result),
            _ => new AgentWorkState(true, true, occurrence.Exception ?? $"The job ended {occurrence.Status}."),
        };
    }

    private static AgentWorkState Refused(string reason) => new(true, true, reason);

    private static Task<Workflow> FindWorkflowAsync(MilvaionDbContext dbContext, Guid id, int projectId, CancellationToken cancellationToken)
        => dbContext.Workflows.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                    .Where(w => w.Id == id && w.ProjectId == projectId && w.IsActive)
                    .Select(Workflow.Projections.Detail)
                    .FirstOrDefaultAsync(cancellationToken);

    private static async Task<AgentWorkState> StartWorkflowAsync(IServiceProvider services, MilvaionDbContext dbContext, AgentWorkRequest request, CancellationToken cancellationToken)
    {
        var projectId = request.Run.ProjectId;
        var workflow = await FindWorkflowAsync(dbContext, request.Id, projectId, cancellationToken);

        if (workflow == null)
            return Refused("The workflow does not exist in this project or is not active.");

        var definition = WorkflowVersioning.GetRunDefinition(workflow, workflow.Version);

        if (definition?.Steps is not { Count: > 0 })
            return Refused($"The workflow '{workflow.Name}' has no steps.");

        var taskJobIds = definition.Steps.Where(s => s.NodeType == WorkflowNodeType.Task).Select(s => s.JobId ?? Guid.Empty).Distinct().ToList();
        var jobs = await dbContext.ScheduledJobs.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                  .Where(j => taskJobIds.Contains(j.Id))
                                  .Select(j => new ScheduledJob { Id = j.Id, JobNameInWorker = j.JobNameInWorker, DisplayName = j.DisplayName })
                                  .ToDictionaryAsync(j => j.Id, cancellationToken);

        if (jobs.Count != taskJobIds.Count)
            return Refused($"A step of the workflow '{workflow.Name}' has no job.");

        JsonNode input;

        try
        {
            input = string.IsNullOrWhiteSpace(request.Arguments) ? new JsonObject() : JsonNode.Parse(request.Arguments);
        }
        catch (System.Text.Json.JsonException)
        {
            return Refused("The arguments are not JSON.");
        }

        if (WorkflowInputSchema.Validate(definition.InputSchema, input) is { Count: > 0 } errors)
            return Refused($"The arguments do not fit the workflow '{workflow.Name}'. {string.Join(' ', errors)}");

        var parentDepth = await dbContext.WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                         .Where(r => r.Id == request.Run.WorkflowRunId)
                                         .Select(r => (int?)r.Depth)
                                         .FirstOrDefaultAsync(cancellationToken) ?? 0;

        if (parentDepth + 1 > WorkflowEngineService.MaxRunDepth)
            return Refused($"Runs can be nested {WorkflowEngineService.MaxRunDepth} deep.");

        var now = DateTime.UtcNow;
        var run = WorkflowRunFactory.Create(workflow, definition, workflow.Version, $"Started by the agent of step {request.Run.WorkflowStepId} of run {request.Run.WorkflowRunId}", now, jobs);

        // The key is the id: a call started again finds the run.
        run.Id = request.Key;
        run.Input = input?.ToJsonString();
        run.ParentRunId = request.Run.WorkflowRunId;
        run.ParentStepId = request.Run.WorkflowStepId;
        run.Depth = parentDepth + 1;
        run.Workflow = null;

        foreach (var occurrence in run.StepOccurrences)
            occurrence.WorkflowRunId = run.Id;

        dbContext.WorkflowRuns.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);

        if (services.GetService<IWorkflowEngineSignal>() is { } signal)
            await signal.WakeAsync(CancellationToken.None);

        return new AgentWorkState(false, false, null);
    }

    /// <summary>
    /// The job's data with the model's arguments: merged over it like a step's input, never evaluated. The arguments may
    /// add fields, but may change a field the job's data has only when the tool's input schema names it: the model must
    /// not be able to redirect the job, for example the address of an HTTP job.
    /// </summary>
    /// <returns>The data, or why the call is not run.</returns>
    internal static (string JobData, string Refusal) BuildJobData(string jobData, AgentWorkRequest request)
    {
        JsonObject arguments;

        try
        {
            arguments = string.IsNullOrWhiteSpace(request.Arguments) ? [] : JsonNode.Parse(request.Arguments) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            arguments = null;
        }

        if (arguments == null)
            return (null, "The arguments must be a JSON object.");

        JsonObject own;

        try
        {
            own = string.IsNullOrWhiteSpace(jobData) ? [] : JsonNode.Parse(jobData) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            own = null;
        }

        if (own == null)
            return (null, "The job's data is not a JSON object, so arguments cannot be given to it.");

        var allowed = (request.Run?.Config?.Tools ?? [])
                      .Where(t => t.Kind == AgentToolKind.Job && t.Id == request.Id)
                      .SelectMany(t => (t.InputSchema?["properties"] as JsonObject)?.Select(p => p.Key) ?? [])
                      .ToHashSet(StringComparer.Ordinal);

        var fixedFields = arguments.Select(a => a.Key).Where(k => own.ContainsKey(k) && !allowed.Contains(k)).ToList();

        if (fixedFields.Count > 0)
            return (null, $"The arguments may not change {string.Join(", ", fixedFields)}: the job sets it. Name it in the tool's input schema to allow it.");

        return (WorkflowTemplates.MergeData(jobData, arguments), null);
    }

    private static async Task<AgentWorkState> StartJobAsync(IServiceProvider services, MilvaionDbContext dbContext, AgentWorkRequest request, CancellationToken cancellationToken)
    {
        var job = await dbContext.ScheduledJobs.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                 .FirstOrDefaultAsync(j => j.Id == request.Id && j.ProjectId == request.Run.ProjectId && j.IsActive && !j.IsExternal, cancellationToken);

        if (job == null)
            return Refused("The job does not exist in this project or is not active.");

        var (jobData, refusal) = BuildJobData(job.JobData, request);

        if (refusal != null)
            return Refused(refusal);

        job.JobData = jobData;

        var now = DateTime.UtcNow;

        // The key is the id: a call started again finds the occurrence.
        var occurrence = new JobOccurrence
        {
            Id = request.Key,
            ProjectId = job.ProjectId,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            JobDisplayName = job.DisplayName,
            ZombieTimeoutMinutes = job.ZombieTimeoutMinutes,
            JobVersion = job.Version,
            CorrelationId = request.Run.WorkflowRunId,
            Status = JobOccurrenceStatus.Queued,
            CreatedAt = now,
        };

        dbContext.JobOccurrences.Add(occurrence);
        await dbContext.SaveChangesAsync(cancellationToken);

        // Counted like a manual trigger, so the counters of the lists and the dashboard know it.
        var stats = services.GetService<Application.Interfaces.Coordination.IStatsStore>();

        if (stats != null)
        {
            await stats.IncrementTotalOccurrencesAsync(CancellationToken.None);
            await stats.IncrementStatusCounterAsync(JobOccurrenceStatus.Queued, CancellationToken.None);
            await stats.TrackExecutionAsync(occurrence.Id, CancellationToken.None);
        }

        string failure = null;

        try
        {
            if (!await services.GetRequiredService<IJobPublisher>().PublishJobAsync(job, occurrence.Id, cancellationToken))
                failure = "The job could not be queued because the message broker is unavailable.";
        }
        catch (SecretResolutionException ex)
        {
            failure = ex.Message;
        }

        if (failure == null)
            return new AgentWorkState(false, false, null);

        var failed = await dbContext.JobOccurrences.Where(o => o.Id == occurrence.Id && o.Status == JobOccurrenceStatus.Queued)
                                                   .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Failed)
                                                                             .SetProperty(o => o.Exception, failure)
                                                                             .SetProperty(o => o.EndTime, (DateTime?)DateTime.UtcNow), CancellationToken.None);

        if (failed > 0 && stats != null)
            await stats.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Failed, CancellationToken.None);

        return Refused(failure);
    }
}
