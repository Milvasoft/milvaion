using Fulow.Application.Dtos.WorkflowDtos;
using Fulow.Application.Interfaces.Workflows;
using Fulow.Application.Workflows;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows.GetWorkflowRunDetail;

/// <summary>
/// Handles the workflow run detail query.
/// </summary>
public class GetWorkflowRunDetailQueryHandler(IFulowRepositoryBase<WorkflowRun> runRepository,
                                               IFulowRepositoryBase<JobOccurrence> occurrenceRepository,
                                               IFulowRepositoryBase<Workflow> workflowRepository,
                                               IFulowRepositoryBase<ScheduledJob> jobRepository,
                                               IFulowRepositoryBase<WorkflowStepRun> stepRunRepository = null,
                                               IWorkflowPayloadStore payloadStore = null) : IInterceptable, IQueryHandler<GetWorkflowRunDetailQuery, WorkflowRunDetailDto>
{
    private readonly IFulowRepositoryBase<WorkflowRun> _runRepository = runRepository;
    private readonly IFulowRepositoryBase<JobOccurrence> _occurrenceRepository = occurrenceRepository;
    private readonly IFulowRepositoryBase<Workflow> _workflowRepository = workflowRepository;
    private readonly IFulowRepositoryBase<ScheduledJob> _jobRepository = jobRepository;

    /// <inheritdoc/>
    public async Task<Response<WorkflowRunDetailDto>> Handle(GetWorkflowRunDetailQuery request, CancellationToken cancellationToken)
    {
        var run = await _runRepository.GetByIdAsync(request.RunId, cancellationToken: cancellationToken);

        if (run == null)
            return Response<WorkflowRunDetailDto>.Success(null, "Workflow run not found.");

        var workflow = await _workflowRepository.GetByIdAsync(run.WorkflowId, projection: Workflow.Projections.Detail, cancellationToken: cancellationToken);

        // The run's version of the workflow, which may have been edited since.
        var definition = workflow == null ? null : WorkflowVersioning.GetRunDefinition(workflow, run);

        var stepOccurrences = await _occurrenceRepository.GetAllAsync(condition: o => o.WorkflowRunId == run.Id, projection: o => o, cancellationToken: cancellationToken);

        var stepDtos = new List<WorkflowStepRunDto>();

        var stepIds = stepOccurrences?.Select(so => so.WorkflowStepId).Where(id => id.HasValue).Select(id => id.Value).Distinct().ToList();

        var steps = definition?.Steps?.Where(s => stepIds.Contains(s.Id)).ToDictionary(s => s.Id) ?? [];

        var stepJobIds = steps.Values.Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();

        // Collect all job IDs including workflow definition jobs
        var allJobIds = stepJobIds.ToHashSet();
        if (definition?.Steps != null)
        {
            foreach (var step in definition.Steps.Where(s => s.JobId.HasValue))
                allJobIds.Add(step.JobId.Value);
        }

        var jobs = allJobIds.Count > 0 ? await _jobRepository.GetAllAsync(j => allJobIds.Contains(j.Id),
                                                                         projection: j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName },
                                                                         cancellationToken: cancellationToken) : [];

        foreach (var occ in stepOccurrences ?? [])
        {
            var step = occ.WorkflowStepId.HasValue && steps.TryGetValue(occ.WorkflowStepId.Value, out var s) ? s : null;

            string jobDisplayName = "Unknown";

            if (step != null && step.JobId.HasValue)
            {
                var job = jobs.FirstOrDefault(j => j.Id == step.JobId.Value);

                jobDisplayName = job?.DisplayName ?? "Unknown";
            }

            stepDtos.Add(new WorkflowStepRunDto
            {
                Id = occ.Id,
                WorkflowStepId = occ.WorkflowStepId ?? Guid.Empty,
                StepName = step?.StepName,
                JobId = step?.JobId ?? Guid.Empty,
                JobDisplayName = jobDisplayName,
                OccurrenceId = occ.Id,
                Status = occ.StepStatus ?? WorkflowStepStatus.Pending,
                OutputData = occ.Result,
                Error = occ.Exception,
                StartTime = occ.StartTime,
                EndTime = occ.EndTime,
                DurationMs = occ.DurationMs,
                RetryCount = occ.StepRetryCount,
                ReusedFromOccurrenceId = occ.ReusedFromOccurrenceId,
                DependsOnStepIds = null,
                Condition = null,
                DelaySeconds = step?.DelaySeconds ?? 0,
                Disabled = step?.Disabled ?? false,
                Order = step?.Order ?? 0,
                PositionX = step?.PositionX,
                PositionY = step?.PositionY,
            });
        }

        var stepRuns = stepRunRepository == null ? [] : (await stepRunRepository.GetAllAsync(s => s.RunId == run.Id && s.Iteration == 0 && s.OccurrenceId == null, cancellationToken: cancellationToken)).ToList();
        // Large outputs are in the payload store.
        if (payloadStore != null && stepRuns.Exists(s => s.PayloadRef != null || s.InputRef != null))
        {
            var loaded = await payloadStore.LoadAsync(stepRuns.SelectMany(s => new[] { s.PayloadRef, s.InputRef }).Where(r => r != null), cancellationToken);

            foreach (var stored in stepRuns.Where(s => s.PayloadRef != null || s.InputRef != null))
            {
                if (stored.PayloadRef != null)
                    stored.Output = loaded.GetValueOrDefault(stored.PayloadRef);

                if (stored.InputRef != null)
                    stored.Input = loaded.GetValueOrDefault(stored.InputRef);
            }
        }

        var iterations = stepRunRepository == null || !stepRuns.Exists(s => s.NodeType is WorkflowNodeType.ForEach or WorkflowNodeType.Agent)
            ? []
            : (await stepRunRepository.GetAllAsync(s => s.RunId == run.Id && s.Iteration > 0,
                                                   projection: s => new WorkflowStepRun { StepId = s.StepId, NodeType = s.NodeType, Iteration = s.Iteration, Status = s.Status, ChildRunId = s.ChildRunId, Error = s.Error, StartedAt = s.StartedAt, EndedAt = s.EndedAt, Output = s.NodeType == WorkflowNodeType.Agent ? s.Output : null, PayloadRef = s.NodeType == WorkflowNodeType.Agent ? s.PayloadRef : null },
                                                   cancellationToken: cancellationToken)).ToList();

        // The iterations of agents are read in full; large ones are in the payload store.
        if (payloadStore != null && iterations.Exists(i => i.PayloadRef != null))
        {
            var loaded = await payloadStore.LoadAsync(iterations.Where(i => i.PayloadRef != null).Select(i => i.PayloadRef), cancellationToken);

            foreach (var stored in iterations.Where(i => i.PayloadRef != null))
                stored.Output = loaded.GetValueOrDefault(stored.PayloadRef);
        }

        foreach (var (stepId, node) in WorkflowRunNodes.Get(run, definition, stepOccurrences ?? [], stepRuns))
        {
            var step = definition.Steps.Find(s => s.Id == stepId);
            var recorded = stepRuns.Find(s => s.StepId == stepId);

            stepDtos.Add(new WorkflowStepRunDto
            {
                Id = stepId,
                WorkflowStepId = stepId,
                StepName = step.StepName,
                Status = node.Status,
                Port = node.Port,
                Error = node.Error,
                OutputData = node.Result,
                StartTime = recorded?.StartedAt ?? node.At,
                EndTime = node.IsFinal ? node.At : null,
                EventName = recorded?.EventName,
                Correlation = recorded?.Correlation,
                WakeAt = recorded?.WakeAt,
                ChildRunId = recorded?.ChildRunId,
                Iterations = step.NodeType == WorkflowNodeType.ForEach
                    ? [.. iterations.Where(i => i.StepId == stepId).OrderBy(i => i.Iteration).Select(i => new WorkflowStepIterationDto { Iteration = i.Iteration, Status = i.Status, ChildRunId = i.ChildRunId, Error = i.Error, StartedAt = i.StartedAt, EndedAt = i.EndedAt })]
                    : [],
                Agent = step.NodeType == WorkflowNodeType.Agent ? WorkflowAgentStepDto.Create(recorded, iterations.Where(i => i.StepId == stepId).OrderBy(i => i.Iteration)) : null,
                Approval = step.NodeType == WorkflowNodeType.Approval && WorkflowApprovals.Read(recorded?.Input) is { } asked
                    ? new WorkflowStepApprovalDto
                    {
                        Title = asked.Title,
                        Message = asked.Message,
                        Channels = asked.Channels ?? [],
                        SentTo = [.. (asked.SentTo ?? []).Select(d => new WorkflowStepApprovalDeliveryDto { Channel = d.Channel, Address = d.Address, SentAt = d.SentAt })],
                    }
                    : null,
                Order = step.Order,
                Disabled = step.Disabled,
                PositionX = step.PositionX,
                PositionY = step.PositionY,
            });
        }

        stepDtos.Sort((a, b) => a.Order.CompareTo(b.Order));

        var jobIds = (definition?.Steps ?? []).Where(s => s.JobId.HasValue).Select(s => s.JobId!.Value).Distinct().ToList();

        var jobNames = new Dictionary<Guid, string>();

        if (jobIds.Count > 0)
            foreach (var job in jobs)
                jobNames[job.Id] = job.DisplayName;

        var dto = new WorkflowRunDetailDto
        {
            Id = run.Id,
            WorkflowId = run.WorkflowId,
            WorkflowName = workflow?.Name,
            WorkflowVersion = run.WorkflowVersion,
            CorrelationId = run.CorrelationId,
            Status = run.Status,
            StartTime = run.StartTime,
            EndTime = run.EndTime,
            DurationMs = run.DurationMs,
            TriggerReason = run.TriggerReason,
            ScheduledAt = run.ScheduledAt,
            RerunOfRunId = run.RerunOfRunId,
            IsTest = run.IsTest,
            ParentRunId = run.ParentRunId,
            ParentStepId = run.ParentStepId,
            Depth = run.Depth,
            Notes = definition?.Notes,
            Input = run.Input == null ? null : JsonNode.Parse(run.Input),
            Error = run.Error,
            StepRuns = stepDtos,
            Steps = definition?.Steps?.Select(s => new WorkflowStepDto
            {
                Id = s.Id,
                NodeType = s.NodeType,
                JobId = s.JobId,
                JobDisplayName = s.JobId.HasValue ? jobNames.GetValueOrDefault(s.JobId.Value, "Unknown") : null,
                StepName = s.StepName,
                Order = s.Order,
                Key = s.Key,
                Config = s.Config,
                Input = s.Input,
                Policy = s.Policy,
                RateLimits = s.RateLimits,
                Disabled = s.Disabled,
                PositionX = s.PositionX,
                PositionY = s.PositionY,
            }).OrderBy(s => s.Order).ToList() ?? [],
            Edges = definition?.Edges?.Select(e => new WorkflowEdgeDto
            {
                SourceStepId = e.SourceStepId,
                TargetStepId = e.TargetStepId,
                SourcePort = e.SourcePort,
                TargetPort = e.TargetPort,
                Label = e.Label,
                Order = e.Order,
            }).OrderBy(e => e.Order).ToList() ?? []
        };

        return Response<WorkflowRunDetailDto>.Success(dto);
    }
}
