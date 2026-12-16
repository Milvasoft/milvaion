using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.InlineTasks;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.UpdateWorkflow;

/// <summary>
/// Handles workflow settings update.
/// </summary>
/// <remarks>
/// Fields are only read when their <c>IsUpdated</c> flag is set, so a caller can rename a workflow or pause it
/// without resending the definition. Runs keep the version they were started with, so a workflow can be edited while
/// runs are active.
/// </remarks>
[Log]
[UserActivityTrack(UserActivity.UpdateWorkflow)]
[Transaction]
public record UpdateWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                            IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                            IWorkerStore WorkerStore,
                                            IMilvaionRepositoryBase<AiConnection> AiConnectionRepository,
                                            IMilvaionRepositoryBase<KnowledgeBase> KnowledgeBaseRepository) : IInterceptable, ICommandHandler<UpdateWorkflowCommand, Guid>
{
    private readonly IMilvaionRepositoryBase<Workflow> _workflowRepository = WorkflowRepository;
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

        // A no-op for what was read from the database.
        WorkflowUpgrader.Upgrade(workflow.Definition);

        // The workflow as it is now, before any change.
        var workflowSnapshot = WorkflowVersioning.CreateSnapshot(workflow);

        // What this update edits: the published definition, or the draft, which starts as a copy of it.
        var existingDefinition = request.Publish ? workflow.Definition : workflow.DraftDefinition ?? workflow.Definition;
        var definition = existingDefinition;
        var existingSteps = workflow.Definition?.Steps ?? [];
        var editedSteps = existingDefinition?.Steps ?? [];

        // Description, tags and the name are labels, and the schedule, time zone, overlap policy, concurrent run limit,
        // deadline and schedule input decide when runs start, not what they do. They are applied but are not a new version.
        bool workflowDefinitionChanged = false;

        if (request.Name.IsUpdated)
        {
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

            // Reset last scheduled run time when cron expression changes so the engine picks up the new
            // schedule immediately.
            if (workflow.CronExpression != newCronExpression)
                workflow.LastScheduledRunAt = null;

            workflow.CronExpression = newCronExpression;
        }

        if (request.TimeZoneId.IsUpdated)
        {
            var timeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId.Value) ? ScheduledJob.DefaultTimeZoneId : request.TimeZoneId.Value;

            // The last run was counted in another zone.
            if ((workflow.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId) != timeZoneId)
                workflow.LastScheduledRunAt = null;

            workflow.TimeZoneId = timeZoneId;
        }

        if (request.OverlapPolicy.IsUpdated)
        {
            workflow.OverlapPolicy = request.OverlapPolicy.Value;
        }

        if (request.MaxConcurrentRuns.IsUpdated)
        {
            workflow.MaxConcurrentRuns = request.MaxConcurrentRuns.Value;
        }

        if ((request.OverlapPolicy.IsUpdated || request.MaxConcurrentRuns.IsUpdated) && !WorkflowOverlap.IsValid(workflow.OverlapPolicy, workflow.MaxConcurrentRuns))
            return Response<Guid>.Error(default, "MaxConcurrentRuns must be at least 1, and needs an overlap policy other than Allow.");

        if (request.ConcurrencyKey.IsUpdated)
            workflow.ConcurrencyKey = string.IsNullOrWhiteSpace(request.ConcurrencyKey.Value) ? null : request.ConcurrencyKey.Value.Trim();

        if (request.ConcurrencyGroup.IsUpdated)
            workflow.ConcurrencyGroup = string.IsNullOrWhiteSpace(request.ConcurrencyGroup.Value) ? null : request.ConcurrencyGroup.Value.Trim();

        if (request.DeadlineSeconds.IsUpdated)
        {
            workflow.DeadlineSeconds = request.DeadlineSeconds.Value;
        }

        if (request.ExposeAsTool.IsUpdated)
            workflow.ExposeAsTool = request.ExposeAsTool.Value;

        if (request.ScheduleInput.IsUpdated)
            workflow.ScheduleInput = request.ScheduleInput.Value?.ToJsonString();

        // Jobs are needed both to validate a supplied definition and to label the snapshot's steps. Loading the
        // union covers a gap in the previous implementation, where a step whose job had been dropped from the new
        // definition was snapshotted without its job name.
        // Resolved once, defensively: IsUpdated true with a null list is a malformed request, not a crash.
        List<CreateWorkflowStepDto> requestedSteps = definitionSupplied ? request.Steps.Value ?? [] : [];
        List<CreateWorkflowEdgeDto> requestedEdges = definitionSupplied ? request.Edges.Value ?? [] : [];

        if (definitionSupplied && requestedSteps.Count == 0)
            return Response<Guid>.Error(default, "Workflow must have at least one step.");

        // An inline step gets its job when it is saved.
        var requestJobIds = requestedSteps.Where(s => s.NodeType == WorkflowNodeType.Task && s.JobId.HasValue && !WorkflowInlineTasks.IsInline(s.Config))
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
            var existingJobIds = jobs.Where(j => j != null).Select(j => j.Id).ToHashSet();

            var missingJobs = requestJobIds.Except(existingJobIds).ToList();

            if (missingJobs.Count > 0 && request.Publish)
                return Response<Guid>.Error(default, $"Jobs not found: {string.Join(", ", missingJobs)}");

            // Validate DAG (no cycles)
            if (!requestedSteps.ValidateDAG(requestedEdges))
                return Response<Guid>.Error(default, "Workflow contains circular dependencies. Steps must form a Directed Acyclic Graph (DAG).");

            var existingStepIdSet = existingSteps.Concat(editedSteps).Select(s => s.Id.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var tempIdToRealId = new Dictionary<string, Guid>();

            foreach (var step in requestedSteps)
                tempIdToRealId[step.TempId] = existingStepIdSet.Contains(step.TempId) ? Guid.Parse(step.TempId) : Guid.CreateVersion7();

            // A client that does not know keys does not know Config and Input either, and would erase them.
            var stepWithoutKey = requestedSteps.FirstOrDefault(s => string.IsNullOrWhiteSpace(s.Key) && existingStepIdSet.Contains(s.TempId));

            if (stepWithoutKey != null)
                return Response<Guid>.Error(default, $"Step '{stepWithoutKey.StepName}', Key: An existing step must be sent with its key.");

            definition = WorkflowDefinitionBuilder.Build(requestedSteps, requestedEdges, tempIdToRealId, existingDefinition?.InputSchema, existingDefinition?.Notes);

            WorkflowUpgrader.KeepVersion1Input(definition, editedSteps);

            // Connections and knowledge bases of the steps that are new or changed: one that was deleted later does not stop
            // other edits, and the step reports it when it runs.
            var savedConfigs = editedSteps.ToDictionary(s => s.Id, s => (s.Config?.ToJsonString(), s.Disabled));
            var changedSteps = definition.Steps.Where(s => !savedConfigs.TryGetValue(s.Id, out var saved) || saved != (s.Config?.ToJsonString(), s.Disabled));

            var referenceError = await WorkflowAiReferences.FindMissingAsync(changedSteps, AiConnectionRepository, KnowledgeBaseRepository, cancellationToken);

            if (referenceError != null)
                return Response<Guid>.Error(default, referenceError);

            // The jobs behind inline steps: made for a draft, brought up to date when published.
            var inlineError = await WorkflowInlineJobs.SyncAsync(workflow, definition, request.Publish, _jobRepository, WorkerStore, cancellationToken);

            if (inlineError != null)
                return Response<Guid>.Error(default, inlineError);
        }

        // A copy, so that the definition it is compared with below stays as it was.
        if (request.InputSchema.IsUpdated || request.Notes.IsUpdated)
        {
            definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                InputSchema = request.InputSchema.IsUpdated ? request.InputSchema.Value : definition?.InputSchema,
                Notes = request.Notes.IsUpdated ? request.Notes.Value : definition?.Notes,
                Steps = definition?.Steps ?? [],
                Edges = definition?.Edges ?? [],
            };
        }

        if (request.Publish)
            workflow.Definition = definition;
        else if (definitionSupplied || request.InputSchema.IsUpdated || request.Notes.IsUpdated)
            workflow.DraftDefinition = definition;

        // Checked when the schedule, its input or the schema changes; other edits must not fail because of it.
        if (workflow.CronExpression != null && (request.CronExpression.IsUpdated || request.ScheduleInput.IsUpdated || (request.InputSchema.IsUpdated && request.Publish)))
        {
            var inputErrors = WorkflowInputSchema.Validate(workflow.Definition?.InputSchema, workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput));

            if (inputErrors.Count > 0)
                return Response<Guid>.Error(default, $"The input of the schedule is not valid. {string.Join(' ', inputErrors)}");
        }

        // Occurrences of removed steps stay: they are the history of past runs.
        var definitionChanged = request.Publish && !WorkflowDefinitionBuilder.AreEqual(existingDefinition, definition);

        // Create version snapshot only if something actually changed
        if (workflowDefinitionChanged || definitionChanged)
            WorkflowVersioning.AddVersion(workflow, workflowSnapshot, [.. jobs]);

        // Update workflow with new JSONB definition
        await _workflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        // Jobs of inline steps that were removed before they were ever published.
        if (definitionSupplied)
            await WorkflowInlineJobs.DeleteUnusedAsync(workflow, _jobRepository, cancellationToken);

        return Response<Guid>.Success(workflow.Id, "Workflow updated successfully.");
    }
}
