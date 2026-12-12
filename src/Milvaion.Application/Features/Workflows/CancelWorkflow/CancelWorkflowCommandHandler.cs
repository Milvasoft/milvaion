using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Utils;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Workflows.CancelWorkflow;

/// <summary>
/// Handles workflow cancellation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CancelWorkflowRun)]
[Transaction]
public record CancelWorkflowCommandHandler(IMilvaionRepositoryBase<WorkflowRun> WorkflowRunRepository,
                                            IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository,
                                            IMilvaionRepositoryBase<WorkflowStepRun> StepRunRepository,
                                            IJobCancellationService CancellationService,
                                            ISchedulerStore RedisScheduler,
                                            IWorkflowEngineSignal EngineSignal = null,
                                            IFlowTriggerDispatcher FlowTriggers = null) : IInterceptable, ICommandHandler<CancelWorkflowCommand, bool>
{
    private readonly IMilvaionRepositoryBase<WorkflowRun> _workflowRunRepository = WorkflowRunRepository;
    private readonly IMilvaionRepositoryBase<JobOccurrence> _occurrenceRepository = OccurrenceRepository;
    private readonly IJobCancellationService _cancellationService = CancellationService;
    private readonly ISchedulerStore _redisScheduler = RedisScheduler;

    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(CancelWorkflowCommand request, CancellationToken cancellationToken)
    {
        var run = await _workflowRunRepository.GetFirstOrDefaultAsync(condition: r => r.Id == request.WorkflowRunId, projection: q => new WorkflowRun
        {
            Id = q.Id,
            ProjectId = q.ProjectId,
            Status = q.Status,
            EndTime = q.EndTime,
            Error = q.Error,
            DurationMs = q.DurationMs,
            StartTime = q.StartTime,
            ParentRunId = q.ParentRunId,
            ParentStepId = q.ParentStepId,
            ParentIteration = q.ParentIteration,
            StepOccurrences = q.StepOccurrences.Select(so => new JobOccurrence
            {
                Id = so.Id,
                // The bulk update writes the row back with its project; without it the row would point at project 0.
                ProjectId = so.ProjectId,
                JobId = so.JobId,
                StepStatus = so.StepStatus,
                Status = so.Status,
                EndTime = so.EndTime,
                Exception = so.Exception
            }).ToList()
        }, cancellationToken: cancellationToken);

        if (run == null)
            return Response<bool>.Error(false, "Workflow run not found.");

        if (run.Status is WorkflowStatus.Completed or WorkflowStatus.Failed or WorkflowStatus.Cancelled or WorkflowStatus.PartiallyCompleted)
            return Response<bool>.Error(false, $"Cannot cancel workflow run in {run.Status} status.");

        var now = DateTime.UtcNow;
        long? durationMs = run.StartTime.HasValue ? (long)(now - run.StartTime.Value).TotalMilliseconds : null;

        // A run that a step of another run started is that step's work: the parent run is looked at once this one has
        // ended. Marked first, before this run is locked: runs are locked in the order of their ids, and a parent is older
        // than the runs it starts.
        if (run.ParentRunId is Guid parentRunId)
            await _workflowRunRepository.ExecuteUpdateAsync(r => r.Id == parentRunId && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running),
                                                            new SetPropertyBuilder<WorkflowRun>().SetPropertyValue(r => r.NextEvaluationAt, (DateTime?)now),
                                                            cancellationToken: cancellationToken);

        // Conditional writes only: the workflow engine and the status tracker change the same rows while this runs, and a
        // run or step that finished in the meantime must keep its outcome.
        var runSetter = new SetPropertyBuilder<WorkflowRun>().SetPropertyValue(r => r.Status, WorkflowStatus.Cancelled)
                                                             .SetPropertyValue(r => r.EndTime, (DateTime?)now)
                                                             .SetPropertyValue(r => r.Error, request.Reason)
                                                             .SetPropertyValue(r => r.DurationMs, durationMs);

        var cancelledRuns = await _workflowRunRepository.ExecuteUpdateAsync(r => r.Id == run.Id && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running),
                                                                            runSetter,
                                                                            cancellationToken: cancellationToken);

        if (cancelledRuns == 0)
            return Response<bool>.Error(false, "The workflow run finished before it could be cancelled.");

        // Runs that SubWorkflow and ForEach steps of this run started end with it; the engine cancels them when it looks at them.
        // One at a time, in the order of their ids, the order an engine pass locks runs in.
        var childIds = (await _workflowRunRepository.GetAllAsync(r => r.ParentRunId == run.Id && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running),
                                                                 projection: r => new WorkflowRun { Id = r.Id },
                                                                 cancellationToken: cancellationToken)).Select(r => r.Id).Order().ToList();
        var children = 0;

        foreach (var childId in childIds)
            children += await _workflowRunRepository.ExecuteUpdateAsync(r => r.Id == childId && (r.Status == WorkflowStatus.Pending || r.Status == WorkflowStatus.Running),
                                                                        new SetPropertyBuilder<WorkflowRun>().SetPropertyValue(r => r.NextEvaluationAt, (DateTime?)now),
                                                                        cancellationToken: cancellationToken);

        // Nodes of the run that wait (for an event, an approval, a child run, a delay) end with it, so nothing answers them
        // any more. All iterations: the items of a ForEach too.
        await StepRunRepository.ExecuteUpdateAsync(s => s.RunId == run.Id && (s.Status == WorkflowStepStatus.Running || s.Status == WorkflowStepStatus.Delayed),
                                                   new SetPropertyBuilder<WorkflowStepRun>().SetPropertyValue(s => s.Status, WorkflowStepStatus.Cancelled)
                                                                                            .SetPropertyValue(s => s.WakeAt, (DateTime?)null)
                                                                                            .SetPropertyValue(s => s.EndedAt, (DateTime?)now)
                                                                                            .SetPropertyValue(s => s.UpdatedAt, now),
                                                   cancellationToken: cancellationToken);

        // The SubWorkflow step, or the ForEach item, that started this run fails like it does when the run fails.
        var parentWoken = false;

        if (run.ParentRunId is Guid parentId)
        {
            var (status, port, error) = WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Cancelled, request.Reason);
            var parentStepId = run.ParentStepId;
            var iteration = run.ParentIteration ?? 0;
            var childRunId = run.Id;

            parentWoken = await StepRunRepository.ExecuteUpdateAsync(s => s.RunId == parentId && s.StepId == parentStepId && s.Iteration == iteration && s.ChildRunId == childRunId && s.Status == WorkflowStepStatus.Running,
                                                                     new SetPropertyBuilder<WorkflowStepRun>().SetPropertyValue(s => s.Status, status)
                                                                                                              .SetPropertyValue(s => s.Port, port)
                                                                                                              .SetPropertyValue(s => s.Error, error)
                                                                                                              .SetPropertyValue(s => s.EndedAt, (DateTime?)now)
                                                                                                              .SetPropertyValue(s => s.UpdatedAt, now),
                                                                     cancellationToken: cancellationToken) > 0;
        }

        if ((children > 0 || parentWoken) && EngineSignal != null)
            await EngineSignal.WakeAsync(CancellationToken.None);

        var runningIds = run.StepOccurrences.Where(o => o.StepStatus == WorkflowStepStatus.Running).Select(o => o.Id).ToList();
        var waitingIds = run.StepOccurrences.Where(o => o.StepStatus is WorkflowStepStatus.Pending or WorkflowStepStatus.Delayed).Select(o => o.Id).ToList();

        var cancelledSteps = 0;
        var skippedSteps = 0;

        if (runningIds.Count > 0)
        {
            var setter = new SetPropertyBuilder<JobOccurrence>().SetPropertyValue(o => o.StepStatus, (WorkflowStepStatus?)WorkflowStepStatus.Cancelled)
                                                                .SetPropertyValue(o => o.Status, JobOccurrenceStatus.Cancelled)
                                                                .SetPropertyValue(o => o.EndTime, (DateTime?)now)
                                                                .SetPropertyValue(o => o.Exception, $"Step cancelled with the workflow run: {request.Reason}");

            cancelledSteps = await _occurrenceRepository.ExecuteUpdateAsync(o => runningIds.Contains(o.Id)
                                                                                 && o.StepStatus == WorkflowStepStatus.Running
                                                                                 && (o.Status == JobOccurrenceStatus.Queued || o.Status == JobOccurrenceStatus.Running),
                                                                            setter,
                                                                            cancellationToken: cancellationToken);
        }

        if (waitingIds.Count > 0)
        {
            var setter = new SetPropertyBuilder<JobOccurrence>().SetPropertyValue(o => o.StepStatus, (WorkflowStepStatus?)WorkflowStepStatus.Skipped)
                                                                .SetPropertyValue(o => o.Status, JobOccurrenceStatus.Skipped)
                                                                .SetPropertyValue(o => o.EndTime, (DateTime?)now)
                                                                .SetPropertyValue(o => o.Exception, $"Step skipped due to workflow cancellation: {request.Reason}");

            skippedSteps = await _occurrenceRepository.ExecuteUpdateAsync(o => waitingIds.Contains(o.Id)
                                                                               && (o.StepStatus == WorkflowStepStatus.Pending || o.StepStatus == WorkflowStepStatus.Delayed),
                                                                          setter,
                                                                          cancellationToken: cancellationToken);
        }

        foreach (var occ in run.StepOccurrences.Where(o => runningIds.Contains(o.Id)))
        {
            try
            {
                await _cancellationService.PublishCancellationAsync(occ.Id, occ.JobId, occ.Id, request.Reason, cancellationToken);
                await _redisScheduler.MarkJobAsCompletedAsync(occ.JobId, cancellationToken);
            }
            catch
            {
                // Non-critical, continue with other cancellations
            }
        }

        // Flow triggers that watch the workflow or the jobs of the cancelled steps. After the transaction of this handler
        // commits, which the dispatcher must see; each end starts a run at most once, so a late or repeated call is harmless.
        if (FlowTriggers != null)
        {
            var runId = run.Id;
            var endedSteps = cancelledSteps > 0 ? runningIds : [];

            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                await FlowTriggers.RunsEndedAsync([runId], CancellationToken.None);
                await FlowTriggers.OccurrencesEndedAsync(endedSteps, CancellationToken.None);
            }, CancellationToken.None);
        }

        return Response<bool>.Success(true, $"Workflow run cancelled. {cancelledSteps} running steps cancelled, {skippedSteps} pending steps skipped.");
    }
}
