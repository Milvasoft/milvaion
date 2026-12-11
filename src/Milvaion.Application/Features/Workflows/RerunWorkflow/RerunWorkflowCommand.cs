using FluentValidation;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.RerunWorkflow;

/// <summary>
/// Runs a finished run again, with the same input and step job data.
/// </summary>
public record RerunWorkflowCommand : ICommand<TriggerWorkflowResponse>
{
    /// <summary>
    /// The finished run.
    /// </summary>
    public Guid RunId { get; set; }

    /// <summary>
    /// Step to start again from. Completed and skipped steps that do not depend on it, or on a step that has to run, keep
    /// their result. Null runs every step.
    /// </summary>
    public Guid? FromStepId { get; set; }

    /// <summary>
    /// Whether to use the workflow version of the run instead of the published one. By default only with <see cref="FromStepId"/>.
    /// </summary>
    public bool? UseOriginalVersion { get; set; }

    /// <summary>
    /// Trigger reason.
    /// </summary>
    public string Reason { get; set; }
}

/// <summary>
/// Validator for <see cref="RerunWorkflowCommand"/>.
/// </summary>
public sealed class RerunWorkflowCommandValidator : AbstractValidator<RerunWorkflowCommand>
{
    /// <inheritdoc cref="RerunWorkflowCommandValidator"/>
    public RerunWorkflowCommandValidator()
    {
        RuleFor(x => x.RunId).NotEmpty();
        RuleFor(x => x.Reason).MaximumLength(500);
    }
}

/// <summary>
/// Handles reruns.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.TriggerWorkflow, TargetType = "WorkflowRun")]
public record RerunWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                          IMilvaionRepositoryBase<WorkflowRun> RunRepository,
                                          IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository,
                                          IMilvaionRepositoryBase<ScheduledJob> JobRepository) : IInterceptable, ICommandHandler<RerunWorkflowCommand, TriggerWorkflowResponse>
{
    /// <inheritdoc/>
    public async Task<Response<TriggerWorkflowResponse>> Handle(RerunWorkflowCommand request, CancellationToken cancellationToken)
    {
        var original = await RunRepository.GetByIdAsync(request.RunId, cancellationToken: cancellationToken);

        if (original == null)
            return Error("Workflow run not found.");

        if (original.Status is WorkflowStatus.Pending or WorkflowStatus.Running)
            return Error("The run has not finished.");

        var workflow = await WorkflowRepository.GetByIdAsync(original.WorkflowId, projection: Workflow.Projections.Detail, cancellationToken: cancellationToken);

        if (workflow == null)
            return Error("Workflow not found.");

        if (!workflow.IsActive)
            return Error("Workflow is not active.");

        var version = request.UseOriginalVersion ?? request.FromStepId != null ? original.WorkflowVersion : workflow.Version;

        if (version != workflow.Version && workflow.Versions?.Any(v => v.Version == version) != true)
            return Error($"The workflow has no version {version}.");

        var definition = WorkflowVersioning.GetRunDefinition(workflow, version);

        if (definition?.Steps is not { Count: > 0 })
            return Error("Workflow has no steps.");

        if (request.FromStepId is { } from && definition.Steps.TrueForAll(s => s.Id != from))
            return Error($"Version {version} of the workflow does not have the step to start from.");

        var jobIds = definition.Steps.Where(s => s.NodeType == WorkflowNodeType.Task).Select(s => s.JobId ?? Guid.Empty).Distinct().ToList();
        var existingJobs = (await JobRepository.GetAllAsync(j => jobIds.Contains(j.Id), projection: j => new ScheduledJob { Id = j.Id }, cancellationToken: cancellationToken)).Select(j => j.Id).ToHashSet();

        if (definition.Steps.Find(s => s.NodeType == WorkflowNodeType.Task && !existingJobs.Contains(s.JobId ?? Guid.Empty)) is { } stepWithoutJob)
            return Error($"The job of step '{stepWithoutJob.StepName}' does not exist.");

        var inputErrors = WorkflowInputSchema.Validate(definition.InputSchema, original.Input == null ? null : JsonNode.Parse(original.Input));

        if (inputErrors.Count > 0)
            return Error($"The input of the run is not valid for version {version}. {string.Join(' ', inputErrors)}");

        var now = DateTime.UtcNow;

        if (await RunRepository.CheckOverlapAsync(workflow, now, cancellationToken) is { } overlap)
            return Error(overlap);

        var run = WorkflowRunFactory.Create(workflow, definition, version, string.IsNullOrWhiteSpace(request.Reason) ? $"Rerun of {original.Id}" : request.Reason, now, await JobRepository.GetJobNamesAsync(definition, cancellationToken));

        run.RerunOfRunId = original.Id;
        run.Input = original.Input;
        run.StepJobData = original.StepJobData;

        if (request.FromStepId.HasValue)
            await KeepResultsAsync(run, original.Id, definition, request.FromStepId.Value, cancellationToken);

        await RunRepository.AddAsync(run, cancellationToken: cancellationToken);

        return Response<TriggerWorkflowResponse>.Success(new TriggerWorkflowResponse { Id = run.Id }, "Workflow triggered successfully.");
    }

    private async Task KeepResultsAsync(WorkflowRun run, Guid originalRunId, WorkflowDefinition definition, Guid fromStepId, CancellationToken cancellationToken)
    {
        var occurrences = (await OccurrenceRepository.GetAllAsync(o => o.WorkflowRunId == originalRunId && o.WorkflowStepId != null, projection: o => o, cancellationToken: cancellationToken))
                          .GroupBy(o => o.WorkflowStepId.Value)
                          .ToDictionary(g => g.Key, g => g.OrderBy(o => o.StartTime ?? o.CreatedAt).Last());

        var kept = WorkflowRunFactory.GetKeptSteps(definition, occurrences, fromStepId);

        foreach (var occurrence in run.StepOccurrences.Where(o => kept.Contains(o.WorkflowStepId.Value)))
        {
            var source = occurrences[occurrence.WorkflowStepId.Value];

            occurrence.ReusedFromOccurrenceId = source.ReusedFromOccurrenceId ?? source.Id;
            occurrence.JobName = source.JobName;
            occurrence.JobDisplayName = source.JobDisplayName;
            occurrence.JobVersion = source.JobVersion;
            occurrence.WorkerId = source.WorkerId;
            occurrence.Status = source.Status;
            occurrence.StepStatus = source.StepStatus;
            occurrence.StartTime = source.StartTime;
            occurrence.EndTime = source.EndTime;
            occurrence.DurationMs = source.DurationMs;
            occurrence.Result = source.Result;
            occurrence.Exception = source.Exception;
        }
    }

    private static Response<TriggerWorkflowResponse> Error(string message) => Response<TriggerWorkflowResponse>.Error(default, message);
}
