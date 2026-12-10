using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Workflows.TriggerWorkflow;

/// <summary>
/// Handles workflow triggering. Creates a WorkflowRun with step runs for all steps.
/// The WorkflowEngine background service picks up Pending runs and dispatches root steps.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.TriggerWorkflow)]
public record TriggerWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                             IMilvaionRepositoryBase<WorkflowRun> RunRepository,
                                             IWorkflowEngineSignal EngineSignal = null,
                                             IMilvaionRepositoryBase<ScheduledJob> JobRepository = null) : IInterceptable, ICommandHandler<TriggerWorkflowCommand, TriggerWorkflowResponse>
{
    private readonly IMilvaionRepositoryBase<Workflow> _workflowRepository = WorkflowRepository;
    private readonly IMilvaionRepositoryBase<WorkflowRun> _runRepository = RunRepository;

    /// <inheritdoc/>
    public async Task<Response<TriggerWorkflowResponse>> Handle(TriggerWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await _workflowRepository.GetByIdAsync(request.WorkflowId, projection: Workflow.Projections.Trigger, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<TriggerWorkflowResponse>.Error(default, "Workflow not found.");

        if (!workflow.IsActive)
            return Response<TriggerWorkflowResponse>.Error(default, "Workflow is not active.");

        var steps = workflow.Definition?.Steps;

        if (steps == null || steps.Count == 0)
            return Response<TriggerWorkflowResponse>.Error(default, "Workflow has no steps.");

        // Workflows saved before Task steps were required to have a job can still hold one without.
        var stepWithoutJob = steps.FirstOrDefault(s => s.NodeType == WorkflowNodeType.Task && !s.JobId.HasValue);

        if (stepWithoutJob != null)
            return Response<TriggerWorkflowResponse>.Error(default, $"Step '{stepWithoutJob.StepName}' has no job assigned.");

        var inputErrors = WorkflowInputSchema.Validate(workflow.Definition.InputSchema, request.Input);

        if (inputErrors.Count > 0)
            return Response<TriggerWorkflowResponse>.Error(default, $"The input is not valid. {string.Join(' ', inputErrors)}");

        var now = DateTime.UtcNow;

        // A time that has already passed (within the validator's slack) just means "now".
        DateTime? scheduledAt = request.ExecuteAt.HasValue && request.ExecuteAt.Value.ToUniversalTime() > now ? request.ExecuteAt.Value.ToUniversalTime() : null;

        // Tells the caller right away. The engine decides again when the run is due.
        if (scheduledAt == null && !request.FromSchedule && await _runRepository.CheckOverlapAsync(workflow, now, cancellationToken) is { } overlap)
            return Response<TriggerWorkflowResponse>.Error(default, overlap);

        var workflowRun = WorkflowRunFactory.Create(workflow, workflow.Definition, workflow.Version, request.Reason ?? "Manual trigger", now, await JobRepository.GetJobNamesAsync(workflow.Definition, cancellationToken));

        workflowRun.StepJobData = request.StepJobData;
        workflowRun.Input = request.Input?.ToJsonString();
        workflowRun.ScheduledAt = scheduledAt;
        workflowRun.TriggerId = request.TriggerId;
        workflowRun.TriggerDepth = request.TriggerDepth;
        workflowRun.NextEvaluationAt = scheduledAt ?? now;

        await _runRepository.AddAsync(workflowRun, cancellationToken: cancellationToken);

        if (scheduledAt == null && EngineSignal != null)
            await EngineSignal.WakeAsync(cancellationToken);

        return Response<TriggerWorkflowResponse>.Success(new TriggerWorkflowResponse
        {
            Id = workflowRun.Id,
            ScheduledAt = scheduledAt,
            ShouldLogActivity = request.ShouldLogActivity
        }, scheduledAt.HasValue
            ? $"Workflow run scheduled for {scheduledAt.Value:O}."
            : "Workflow triggered successfully. The engine will start executing root steps.");
    }
}
