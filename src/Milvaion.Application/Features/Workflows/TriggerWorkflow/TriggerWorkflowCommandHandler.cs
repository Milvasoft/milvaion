using Milvaion.Application.Dtos.WorkflowDtos;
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
                                             IMilvaionRepositoryBase<WorkflowRun> RunRepository) : IInterceptable, ICommandHandler<TriggerWorkflowCommand, TriggerWorkflowResponse>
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

        var correlationId = Guid.CreateVersion7();
        var now = DateTime.UtcNow;

        // A time that has already passed (within the validator's slack) just means "now".
        DateTime? scheduledAt = request.ExecuteAt.HasValue && request.ExecuteAt.Value.ToUniversalTime() > now ? request.ExecuteAt.Value.ToUniversalTime() : null;

        // Tells the caller right away. The engine decides again when the run is due.
        if (workflow.OverlapPolicy == WorkflowOverlapPolicy.Skip && scheduledAt == null && !request.FromSchedule)
        {
            var active = await _runRepository.GetCountAsync(r => r.WorkflowId == workflow.Id && (r.Status == WorkflowStatus.Running || (r.Status == WorkflowStatus.Pending && (r.ScheduledAt == null || r.ScheduledAt <= now))), cancellationToken: cancellationToken);

            if (active >= WorkflowOverlap.GetLimit(workflow))
                return Response<TriggerWorkflowResponse>.Error(default, $"The workflow already has {active} active run(s), and its overlap policy is Skip.");
        }

        // The run and its step occurrences copy the workflow's project, so a cron trigger from the engine lands there too.
        var workflowRun = new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            WorkflowVersion = workflow.Version,
            CorrelationId = correlationId,
            Status = WorkflowStatus.Pending,
            TriggerReason = request.Reason ?? "Manual trigger",
            StepJobData = request.StepJobData,
            Input = request.Input?.ToJsonString(),
            ScheduledAt = scheduledAt,
            CreatedAt = now,
        };

        // Pre-create one JobOccurrence per task step in Pending state.
        // Virtual nodes (Condition, Merge, Trigger) are handled in-memory by WorkflowEngineService.
        // WorkflowEngineService picks these up and dispatches them when dependencies are satisfied.
        foreach (var step in steps.Where(s => s.NodeType == WorkflowNodeType.Task).OrderBy(s => s.Order))
        {
            workflowRun.StepOccurrences.Add(new JobOccurrence
            {
                Id = Guid.CreateVersion7(),
                ProjectId = workflow.ProjectId,
                WorkflowRunId = workflowRun.Id,
                WorkflowStepId = step.Id,
                JobId = step.JobId!.Value,
                CorrelationId = correlationId,
                StepStatus = WorkflowStepStatus.Pending,
                Status = JobOccurrenceStatus.Queued,
                CreatedAt = now,
            });
        }

        await _runRepository.AddAsync(workflowRun, cancellationToken: cancellationToken);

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
