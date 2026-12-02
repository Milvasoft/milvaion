using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.UpdateWorkflow;

/// <summary>
/// Handles workflow settings update.
/// </summary>
/// <remarks>
/// Fields are only read when their <c>IsUpdated</c> flag is set, so a caller can rename a workflow or pause it
/// without resending the definition. The graph is only rebuilt - and the active-run guard only applies - when
/// steps and edges are actually supplied. That is what allows a running workflow to be paused, which the previous
/// full-replace shape made impossible.
/// </remarks>
[Log]
[UserActivityTrack(UserActivity.UpdateWorkflow)]
[Transaction]
public record UpdateWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                            IMilvaionRepositoryBase<WorkflowRun> RunRepository,
                                            IMilvaionRepositoryBase<ScheduledJob> JobRepository) : IInterceptable, ICommandHandler<UpdateWorkflowCommand, Guid>
{
    private readonly IMilvaionRepositoryBase<Workflow> _workflowRepository = WorkflowRepository;
    private readonly IMilvaionRepositoryBase<WorkflowRun> _runRepository = RunRepository;
    private readonly IMilvaionRepositoryBase<ScheduledJob> _jobRepository = JobRepository;

    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await _workflowRepository.GetByIdAsync(request.WorkflowId, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<Guid>.Error(default, "Workflow not found.");

        // Steps and edges are one unit. Rebuilding the graph from steps alone would drop every edge, so refuse
        // rather than quietly destroy the connections.
        if (request.Steps.IsUpdated != request.Edges.IsUpdated)
            return Response<Guid>.Error(default, "Steps and edges must be updated together. Send both, or neither.");

        var definitionSupplied = request.Steps.IsUpdated;

        // Snapshot of the workflow as it is now, taken before any mutation.
        WorkflowSnapshot workflowSnapshot = new()
        {
            Id = workflow.Id,
            Name = workflow.Name,
            Description = workflow.Description,
            Tags = workflow.Tags,
            IsActive = workflow.IsActive,
            FailureStrategy = workflow.FailureStrategy,
            MaxStepRetries = workflow.MaxStepRetries,
            MaxRetryAfter = workflow.MaxRetryAfter,
            TimeoutSeconds = workflow.TimeoutSeconds,
            Version = workflow.Version,
            CronExpression = workflow.CronExpression,
            TimeZoneId = workflow.TimeZoneId,
            OverlapPolicy = workflow.OverlapPolicy,
            MaxConcurrentRuns = workflow.MaxConcurrentRuns,
            DeadlineSeconds = workflow.DeadlineSeconds,
            LastScheduledRunAt = workflow.LastScheduledRunAt,
            CreationDate = workflow.CreationDate,
            CreatorUserName = workflow.CreatorUserName,
            LastModificationDate = workflow.LastModificationDate,
            LastModifierUserName = workflow.LastModifierUserName,
            SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
            InputSchema = workflow.Definition?.InputSchema,
            Notes = workflow.Definition?.Notes,
            Steps = [],
        };

        // A no-op for what was read from the database.
        WorkflowUpgrader.Upgrade(workflow.Definition);

        var existingDefinition = workflow.Definition;
        var existingSteps = workflow.Definition?.Steps ?? [];
        var existingEdges = workflow.Definition?.Edges ?? [];

        // Description and tags are metadata: they are applied but, as before, do not on their own constitute a
        // definition change worth a new version.
        bool workflowDefinitionChanged = false;

        if (request.Name.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.Name != request.Name.Value;
            workflow.Name = request.Name.Value;
        }

        if (request.Description.IsUpdated)
            workflow.Description = request.Description.Value;

        if (request.Tags.IsUpdated)
            workflow.Tags = request.Tags.Value;

        if (request.IsActive.IsUpdated)
        {
            // Pausing or resuming does not change what the workflow does, so it is not a new version.
            workflow.IsActive = request.IsActive.Value;
        }

        if (request.FailureStrategy.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.FailureStrategy != request.FailureStrategy.Value;
            workflow.FailureStrategy = request.FailureStrategy.Value;
        }

        if (request.MaxStepRetries.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.MaxStepRetries != request.MaxStepRetries.Value;
            workflow.MaxStepRetries = request.MaxStepRetries.Value;
        }

        if (request.MaxRetryAfter.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.MaxRetryAfter != request.MaxRetryAfter.Value;
            workflow.MaxRetryAfter = request.MaxRetryAfter.Value;
        }

        if (request.TimeoutSeconds.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.TimeoutSeconds != request.TimeoutSeconds.Value;
            workflow.TimeoutSeconds = request.TimeoutSeconds.Value;
        }

        if (request.CronExpression.IsUpdated)
        {
            var newCronExpression = string.IsNullOrWhiteSpace(request.CronExpression.Value) ? null : request.CronExpression.Value;

            if (workflow.CronExpression != newCronExpression)
            {
                workflowDefinitionChanged = true;

                // Reset last scheduled run time when cron expression changes so the engine picks up the new
                // schedule immediately.
                workflow.LastScheduledRunAt = null;
            }

            workflow.CronExpression = newCronExpression;
        }

        if (request.TimeZoneId.IsUpdated)
        {
            var timeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId.Value) ? ScheduledJob.DefaultTimeZoneId : request.TimeZoneId.Value;

            if ((workflow.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId) != timeZoneId)
            {
                workflowDefinitionChanged = true;

                // The last run was counted in another zone.
                workflow.LastScheduledRunAt = null;
            }

            workflow.TimeZoneId = timeZoneId;
        }

        if (request.OverlapPolicy.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.OverlapPolicy != request.OverlapPolicy.Value;
            workflow.OverlapPolicy = request.OverlapPolicy.Value;
        }

        if (request.MaxConcurrentRuns.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.MaxConcurrentRuns != request.MaxConcurrentRuns.Value;
            workflow.MaxConcurrentRuns = request.MaxConcurrentRuns.Value;
        }

        if ((request.OverlapPolicy.IsUpdated || request.MaxConcurrentRuns.IsUpdated) && !WorkflowOverlap.IsValid(workflow.OverlapPolicy, workflow.MaxConcurrentRuns))
            return Response<Guid>.Error(default, "MaxConcurrentRuns must be at least 1, and needs the overlap policy Skip or Queue.");

        if (request.DeadlineSeconds.IsUpdated)
        {
            workflowDefinitionChanged |= workflow.DeadlineSeconds != request.DeadlineSeconds.Value;
            workflow.DeadlineSeconds = request.DeadlineSeconds.Value;
        }

        if (request.ScheduleInput.IsUpdated)
            workflow.ScheduleInput = request.ScheduleInput.Value?.ToJsonString();

        workflow.Versions ??= [];

        // Jobs are needed both to validate a supplied definition and to label the snapshot's steps. Loading the
        // union covers a gap in the previous implementation, where a step whose job had been dropped from the new
        // definition was snapshotted without its job name.
        // Resolved once, defensively: IsUpdated true with a null list is a malformed request, not a crash.
        List<CreateWorkflowStepDto> requestedSteps = definitionSupplied ? request.Steps.Value ?? [] : [];
        List<CreateWorkflowEdgeDto> requestedEdges = definitionSupplied ? request.Edges.Value ?? [] : [];

        if (definitionSupplied && requestedSteps.Count == 0)
            return Response<Guid>.Error(default, "Workflow must have at least one step.");

        var requestJobIds = requestedSteps.Where(s => s.NodeType == WorkflowNodeType.Task && s.JobId.HasValue)
                                          .Select(s => s.JobId!.Value)
                                          .Distinct()
                                          .ToList();

        var snapshotJobIds = existingSteps.Where(s => s.JobId.HasValue).Select(s => s.JobId!.Value).Distinct().ToList();

        var allJobIds = requestJobIds.Union(snapshotJobIds).ToList();

        var jobs = allJobIds.Count > 0
            ? await _jobRepository.GetAllAsync(j => allJobIds.Contains(j.Id),
                                               projection: j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName, Version = j.Version },
                                               cancellationToken: cancellationToken)
            : [];

        if (definitionSupplied)
        {
            // Block definition changes while runs are in flight. Metadata-only updates deliberately skip this,
            // so a misbehaving workflow can still be paused mid-run.
            var activeRuns = await _runRepository.GetAllAsync<WorkflowRun>(condition: r => r.WorkflowId == request.WorkflowId && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running),
                                                                          projection: r => new() { Id = r.Id },
                                                                          conditionAfterProjection: null,
                                                                          tracking: false,
                                                                          splitQuery: false,
                                                                          cancellationToken: cancellationToken);

            if (!activeRuns.IsNullOrEmpty())
                return Response<Guid>.Error(default, "Cannot update steps while there are active workflow runs. Please wait for them to complete.");

            var existingJobIds = jobs.Where(j => j != null).Select(j => j.Id).ToHashSet();

            var missingJobs = requestJobIds.Except(existingJobIds).ToList();

            if (missingJobs.Count > 0)
                return Response<Guid>.Error(default, $"Jobs not found: {string.Join(", ", missingJobs)}");

            // Validate DAG (no cycles)
            if (!requestedSteps.ValidateDAG(requestedEdges))
                return Response<Guid>.Error(default, "Workflow contains circular dependencies. Steps must form a Directed Acyclic Graph (DAG).");

            var existingStepIdSet = existingSteps.Select(s => s.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var tempIdToRealId = new Dictionary<string, Guid>();

            foreach (var step in requestedSteps)
                tempIdToRealId[step.TempId] = existingStepIdSet.Contains(step.TempId) ? Guid.Parse(step.TempId) : Guid.CreateVersion7();

            // A client that does not know keys does not know Config and Input either, and would erase them.
            var stepWithoutKey = requestedSteps.FirstOrDefault(s => string.IsNullOrWhiteSpace(s.Key) && existingStepIdSet.Contains(s.TempId));

            if (stepWithoutKey != null)
                return Response<Guid>.Error(default, $"Step '{stepWithoutKey.StepName}', Key: An existing step must be sent with its key.");

            workflow.Definition = WorkflowDefinitionBuilder.Build(requestedSteps, requestedEdges, tempIdToRealId, existingDefinition?.InputSchema, existingDefinition?.Notes);

            WorkflowUpgrader.KeepVersion1Input(workflow.Definition, existingSteps);
        }

        // A copy, so that the definition it is compared with below stays as it was.
        if (request.InputSchema.IsUpdated || request.Notes.IsUpdated)
        {
            workflow.Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                InputSchema = request.InputSchema.IsUpdated ? request.InputSchema.Value : workflow.Definition?.InputSchema,
                Notes = request.Notes.IsUpdated ? request.Notes.Value : workflow.Definition?.Notes,
                Steps = workflow.Definition?.Steps ?? [],
                Edges = workflow.Definition?.Edges ?? [],
            };
        }

        // Checked when the schedule, its input or the schema changes; other edits must not fail because of it.
        if (workflow.CronExpression != null && (request.CronExpression.IsUpdated || request.ScheduleInput.IsUpdated || request.InputSchema.IsUpdated))
        {
            var inputErrors = WorkflowInputSchema.Validate(workflow.Definition?.InputSchema, workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput));

            if (inputErrors.Count > 0)
                return Response<Guid>.Error(default, $"The input of the schedule is not valid. {string.Join(' ', inputErrors)}");
        }

        // Occurrences of removed steps stay: they are the history of past runs.
        var stepsActuallyChanged = !WorkflowDefinitionBuilder.AreEqual(existingDefinition, workflow.Definition);

        // Create version snapshot only if something actually changed
        if (workflowDefinitionChanged || stepsActuallyChanged)
        {
            // Create snapshot of current workflow before changes
            workflowSnapshot.Steps = existingSteps.ConvertAll(s =>
            {
                var step = WorkflowUpgrader.ToSnapshot(s, workflow.Id);
                var job = s.JobId.HasValue ? jobs.FirstOrDefault(j => j.Id == s.JobId.Value) : null;

                step.JobName = job?.DisplayName;
                step.JobVersion = s.JobId.HasValue ? job?.Version ?? 1 : 0;

                return step;
            });

            workflowSnapshot.Edges = existingEdges.ConvertAll(e => WorkflowUpgrader.ToSnapshot(e, workflow.Id));

            workflow.Versions.Add(workflowSnapshot);
            workflow.Version++;
        }

        // Update workflow with new JSONB definition
        await _workflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        return Response<Guid>.Success(workflow.Id, "Workflow updated successfully.");
    }
}
