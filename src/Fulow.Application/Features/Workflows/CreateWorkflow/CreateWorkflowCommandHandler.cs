using Fulow.Application.Features.Workflows.InlineTasks;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Workflows.CreateWorkflow;

/// <summary>
/// Handles workflow creation with DAG validation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateWorkflow)]
[Transaction]
public record CreateWorkflowCommandHandler(IFulowRepositoryBase<Workflow> WorkflowRepository,
                                            IFulowRepositoryBase<ScheduledJob> JobRepository,
                                            IWorkerStore WorkerStore,
                                            IFulowRepositoryBase<AiConnection> AiConnectionRepository,
                                            IFulowRepositoryBase<KnowledgeBase> KnowledgeBaseRepository) : IInterceptable, ICommandHandler<CreateWorkflowCommand, Guid>
{
    private readonly IFulowRepositoryBase<Workflow> _workflowRepository = WorkflowRepository;
    private readonly IFulowRepositoryBase<ScheduledJob> _jobRepository = JobRepository;

    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateWorkflowCommand request, CancellationToken cancellationToken)
    {
        if (request.Steps == null || request.Steps.Count == 0)
            return Response<Guid>.Error(default, "Workflow must have at least one step.");

        // Validate all referenced jobs exist
        var jobIds = request.Steps.Where(s => s.NodeType == WorkflowNodeType.Task && s.JobId.HasValue && !WorkflowInlineTasks.IsInline(s.Config)).Select(s => s.JobId!.Value).Distinct().ToList();

        var jobs = await _jobRepository.GetAllAsync(j => jobIds.Contains(j.Id), projection: ScheduledJob.Projections.OnlyId, cancellationToken: cancellationToken);

        var missingJobs = jobIds.Except(jobs.Select(j => j.Id)).ToList();

        if (missingJobs.Count > 0)
            return Response<Guid>.Error(default, $"Jobs not found: {string.Join(", ", missingJobs)}");

        var tempIdToRealId = new Dictionary<string, Guid>();

        foreach (var step in request.Steps)
            tempIdToRealId[step.TempId] = Guid.CreateVersion7();

        // Validate DAG (no cycles)
        if (!request.Steps.ValidateDAG(request.Edges))
            return Response<Guid>.Error(default, "Workflow contains circular dependencies. Steps must form a Directed Acyclic Graph (DAG).");

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = request.Name,
            Description = request.Description,
            Tags = request.Tags,
            IsActive = request.IsActive,
            FailureStrategy = request.FailureStrategy,
            MaxStepRetries = request.MaxStepRetries,
            MaxRetryAfter = request.MaxRetryAfter,
            TimeoutSeconds = request.TimeoutSeconds,
            CronExpression = request.CronExpression,
            TimeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId) ? ScheduledJob.DefaultTimeZoneId : request.TimeZoneId,
            OverlapPolicy = request.OverlapPolicy,
            MaxConcurrentRuns = request.MaxConcurrentRuns,
            ConcurrencyKey = string.IsNullOrWhiteSpace(request.ConcurrencyKey) ? null : request.ConcurrencyKey.Trim(),
            ConcurrencyGroup = string.IsNullOrWhiteSpace(request.ConcurrencyGroup) ? null : request.ConcurrencyGroup.Trim(),
            DeadlineSeconds = request.DeadlineSeconds,
            ExposeAsTool = request.ExposeAsTool,
            ScheduleInput = request.ScheduleInput?.ToJsonString(),
            Version = 1,
            Definition = WorkflowDefinitionBuilder.Build(request.Steps, request.Edges, tempIdToRealId, request.InputSchema, request.Notes),
        };

        var referenceError = await WorkflowAiReferences.FindMissingAsync(workflow.Definition.Steps, AiConnectionRepository, KnowledgeBaseRepository, cancellationToken);

        if (referenceError != null)
            return Response<Guid>.Error(default, referenceError);

        // The jobs behind inline steps.
        var inlineError = await WorkflowInlineJobs.SyncAsync(workflow, workflow.Definition, true, _jobRepository, WorkerStore, cancellationToken);

        if (inlineError != null)
            return Response<Guid>.Error(default, inlineError);

        await _workflowRepository.AddAsync(workflow, cancellationToken: cancellationToken);

        return Response<Guid>.Success(workflow.Id, "Workflow created successfully.");
    }
}
