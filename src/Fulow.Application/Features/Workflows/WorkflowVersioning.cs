using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Workflows;
using System.Text.Json;

namespace Fulow.Application.Features.Workflows;

/// <summary>
/// Versions of a workflow and what it takes to publish a definition.
/// </summary>
public static class WorkflowVersioning
{
    /// <summary>
    /// The workflow as it is now, to be stored as a version. Call before changing it. The name and the settings that
    /// decide when runs start (schedule, time zone, overlap policy, concurrent run limit, deadline) are not part of a
    /// version: they are left out, and ignored where older versions still hold them.
    /// </summary>
    public static WorkflowSnapshot CreateSnapshot(Workflow workflow) => new()
    {
        Id = workflow.Id,
        Description = workflow.Description,
        Tags = workflow.Tags,
        IsActive = workflow.IsActive,
        FailureStrategy = workflow.FailureStrategy,
        MaxStepRetries = workflow.MaxStepRetries,
        MaxRetryAfter = workflow.MaxRetryAfter,
        TimeoutSeconds = workflow.TimeoutSeconds,
        Version = workflow.Version,
        CreationDate = workflow.CreationDate,
        CreatorUserName = workflow.CreatorUserName,
        LastModificationDate = workflow.LastModificationDate,
        LastModifierUserName = workflow.LastModifierUserName,
        SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
        InputSchema = workflow.Definition?.InputSchema,
        Notes = workflow.Definition?.Notes,
        Steps = (workflow.Definition?.Steps ?? []).ConvertAll(s => WorkflowUpgrader.ToSnapshot(s, workflow.Id)),
        Edges = (workflow.Definition?.Edges ?? []).ConvertAll(e => WorkflowUpgrader.ToSnapshot(e, workflow.Id)),
    };

    /// <summary>
    /// Stores the previous state of the workflow as a version and moves on to the next one. Runs that are active keep
    /// using their version.
    /// </summary>
    /// <param name="workflow">Workflow with the new state.</param>
    /// <param name="previous">Its state before the change.</param>
    /// <param name="jobs">Jobs of the previous steps, for their names.</param>
    public static void AddVersion(Workflow workflow, WorkflowSnapshot previous, List<ScheduledJob> jobs)
    {
        foreach (var step in previous.Steps.Where(s => s.JobId.HasValue))
        {
            var job = jobs.FirstOrDefault(j => j?.Id == step.JobId.Value);

            step.JobName = job?.DisplayName;
            step.JobVersion = job?.Version ?? 1;
        }

        workflow.Versions ??= [];
        workflow.Versions.Add(previous);
        workflow.Version++;
    }

    /// <summary>
    /// Why a stored definition cannot be published; empty when it can.
    /// </summary>
    /// <param name="definition">The definition.</param>
    /// <param name="existingJobIds">Jobs that exist.</param>
    public static List<string> Validate(WorkflowDefinition definition, IEnumerable<Guid> existingJobIds)
    {
        if (definition?.Steps is not { Count: > 0 })
            return ["Workflow must have at least one step."];

        var steps = definition.Steps.ConvertAll(s => new CreateWorkflowStepDto
        {
            TempId = s.Id.ToString(),
            Key = s.Key,
            NodeType = s.NodeType,
            JobId = s.JobId,
            StepName = s.StepName,
            Config = s.Config,
            Input = s.Input,
            Policy = s.Policy,
            RateLimits = s.RateLimits,
        });

        var edges = definition.Edges.ConvertAll(e => new CreateWorkflowEdgeDto { SourceTempId = e.SourceStepId.ToString(), TargetTempId = e.TargetStepId.ToString(), SourcePort = e.SourcePort });

        var errors = WorkflowDefinitionRules.Validate(steps, edges);
        var jobIds = existingJobIds.ToHashSet();

        errors.AddRange(WorkflowInputSchema.CheckSchema(definition.InputSchema));
        errors.AddRange(steps.Where(s => s.NodeType == WorkflowNodeType.Task && (s.JobId is not Guid jobId || !jobIds.Contains(jobId)))
                             .Select(s => $"Step '{s.StepName}', JobId: {(s.JobId == null ? "Task nodes must have a Job." : "The job does not exist.")}"));

        // Steps inside a ForEach or TryCatch run jobs too.
        errors.AddRange(WorkflowInlineBody.Flatten(definition.Steps)
                                          .Except(definition.Steps)
                                          .Where(s => s.NodeType == WorkflowNodeType.Task && (s.JobId is not Guid jobId || !jobIds.Contains(jobId)))
                                          .Select(s => $"Step '{s.StepName ?? s.Key}', JobId: {(s.JobId == null ? "Task nodes must have a Job." : "The job does not exist.")}"));

        if (!steps.ValidateDAG(edges))
            errors.Add("Workflow contains circular dependencies. Steps must form a Directed Acyclic Graph (DAG).");

        return errors;
    }

    /// <summary>
    /// The definition a run executes: the copy a test run carries, otherwise the run's version of the workflow.
    /// </summary>
    public static WorkflowDefinition GetRunDefinition(Workflow workflow, WorkflowRun run)
    {
        if (run?.TestDefinition is { } test)
        {
            WorkflowUpgrader.Upgrade(test);

            return test;
        }

        return workflow == null || run == null ? null : GetRunDefinition(workflow, run.WorkflowVersion);
    }

    /// <summary>
    /// The definition of a version of the workflow: the published one, or a stored version.
    /// </summary>
    public static WorkflowDefinition GetRunDefinition(Workflow workflow, int version)
    {
        var snapshot = workflow.Version != version ? workflow.Versions?.FirstOrDefault(v => v.Version == version && v.Steps != null) : null;
        var definition = snapshot == null ? workflow.Definition : WorkflowUpgrader.ToDefinition(snapshot);

        // A no-op for what was read from the database.
        WorkflowUpgrader.Upgrade(definition);

        return definition;
    }

    /// <summary>
    /// The definition of a version, or null when there is none.
    /// </summary>
    /// <param name="workflow">Workflow.</param>
    /// <param name="version">A version number, <c>published</c> or <c>draft</c>.</param>
    public static WorkflowSnapshot Find(Workflow workflow, string version)
    {
        if (string.IsNullOrWhiteSpace(version) || version == "published" || version == $"{workflow.Version}")
            return CreateSnapshot(workflow);

        if (version == "draft")
        {
            if (workflow.DraftDefinition == null)
                return null;

            // A draft has no settings of its own.
            var draft = CreateSnapshot(workflow);

            draft.InputSchema = workflow.DraftDefinition.InputSchema;
            draft.Notes = workflow.DraftDefinition.Notes;
            draft.Steps = workflow.DraftDefinition.Steps.ConvertAll(s => WorkflowUpgrader.ToSnapshot(s, workflow.Id));
            draft.Edges = workflow.DraftDefinition.Edges.ConvertAll(e => WorkflowUpgrader.ToSnapshot(e, workflow.Id));

            return draft;
        }

        var stored = int.TryParse(version, out var number) ? workflow.Versions?.FirstOrDefault(v => v.Version == number) : null;

        return stored == null ? null : WithoutSettings(stored);
    }

    /// <summary>
    /// A copy of a stored version without the settings that older versions still hold, so they are neither compared nor restored.
    /// </summary>
    private static WorkflowSnapshot WithoutSettings(WorkflowSnapshot stored)
    {
        var copy = JsonSerializer.Deserialize<WorkflowSnapshot>(JsonSerializer.Serialize(stored));

        copy.Name = null;
        copy.CronExpression = null;
        copy.TimeZoneId = null;
        copy.OverlapPolicy = default;
        copy.MaxConcurrentRuns = null;
        copy.DeadlineSeconds = null;
        copy.LastScheduledRunAt = null;

        return copy;
    }
}
