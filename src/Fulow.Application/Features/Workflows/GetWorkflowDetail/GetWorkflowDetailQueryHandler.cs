using Fulow.Application.Dtos.WorkflowDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows.GetWorkflowDetail;

/// <summary>
/// Handles the workflow detail query.
/// </summary>
public class GetWorkflowDetailQueryHandler(IFulowRepositoryBase<Workflow> workflowRepository,
                                            IFulowRepositoryBase<ScheduledJob> jobRepository,
                                            IFulowRepositoryBase<ConnectorConnection> connectionRepository) : IInterceptable, IQueryHandler<GetWorkflowDetailQuery, WorkflowDetailDto>
{
    private readonly IFulowRepositoryBase<Workflow> _workflowRepository = workflowRepository;
    private readonly IFulowRepositoryBase<ScheduledJob> _jobRepository = jobRepository;

    /// <inheritdoc/>
    public async Task<Response<WorkflowDetailDto>> Handle(GetWorkflowDetailQuery request, CancellationToken cancellationToken)
    {
        var workflow = await _workflowRepository.GetByIdAsync(request.WorkflowId, projection: Workflow.Projections.Detail, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<WorkflowDetailDto>.Success(null, "Workflow not found");

        // Get job info for steps (display name, workerId, jobNameInWorker for schema lookup)
        var jobIds = (workflow.Definition?.Steps ?? []).Concat(workflow.DraftDefinition?.Steps ?? []).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();
        var jobInfoById = new Dictionary<Guid, (string DisplayName, string WorkerId, string JobNameInWorker, string Service)>();

        var jobs = await _jobRepository.GetAllAsync(j => jobIds.Contains(j.Id),
                                                         projection: j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName, WorkerId = j.WorkerId, JobNameInWorker = j.JobNameInWorker, JobData = j.JobData },
                                                         cancellationToken: cancellationToken);

        // Connector steps name a connection; its connector is the service shown on the node.
        Dictionary<string, string> connectorByConnection = null;

        if (jobs.Any(j => StepServices.UsesConnector(j.JobData)))
        {
            var connections = await connectionRepository.GetAllAsync(projection: c => new ConnectorConnection { Name = c.Name, ConnectorKey = c.ConnectorKey }, cancellationToken: cancellationToken);

            connectorByConnection = connections.GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().ConnectorKey, StringComparer.OrdinalIgnoreCase);
        }

        foreach (var job in jobs)
            jobInfoById[job.Id] = (job.DisplayName, job.WorkerId, job.JobNameInWorker, StepServices.Of(job.JobNameInWorker, job.JobData, connectorByConnection));

        var dto = new WorkflowDetailDto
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
            TimeZoneId = workflow.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId,
            OverlapPolicy = workflow.OverlapPolicy,
            MaxConcurrentRuns = workflow.MaxConcurrentRuns,
            ConcurrencyKey = workflow.ConcurrencyKey,
            ConcurrencyGroup = workflow.ConcurrencyGroup,
            DeadlineSeconds = workflow.DeadlineSeconds,
            ExposeAsTool = workflow.ExposeAsTool,
            ScheduleInput = workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput),
            LastScheduledRunAt = workflow.LastScheduledRunAt,
            WorkflowVersions = workflow.Versions?.OrderByDescending(i => i.Version).ToList(),
            AuditInfo = new AuditDto<Guid>(workflow),
            InputSchema = workflow.Definition?.InputSchema,
            Notes = workflow.Definition?.Notes,
            Steps = ToSteps(workflow.Definition),
            Edges = ToEdges(workflow.Definition),
            Draft = workflow.DraftDefinition == null ? null : new WorkflowDraftDto
            {
                Steps = ToSteps(workflow.DraftDefinition),
                Edges = ToEdges(workflow.DraftDefinition),
                InputSchema = workflow.DraftDefinition.InputSchema,
                Notes = workflow.DraftDefinition.Notes,
            },
        };

        return Response<WorkflowDetailDto>.Success(dto);

        List<WorkflowStepDto> ToSteps(WorkflowDefinition definition) => [.. (definition?.Steps ?? []).Select(s =>
        {
            jobInfoById.TryGetValue(s.JobId ?? Guid.Empty, out var ji);

            return new WorkflowStepDto
            {
                Id = s.Id,
                NodeType = s.NodeType,
                JobId = s.JobId,
                JobDisplayName = ji.DisplayName,
                WorkerId = ji.WorkerId,
                JobNameInWorker = ji.JobNameInWorker,
                Service = ji.Service,
                StepName = s.StepName,
                Order = s.Order,
                Key = s.Key,
                Config = s.Config,
                Input = s.Input,
                Policy = s.Policy,
                RateLimits = s.RateLimits,
                DelaySeconds = s.DelaySeconds,
                Disabled = s.Disabled,
                PositionX = s.PositionX,
                PositionY = s.PositionY,
            };
        }).OrderBy(s => s.Order)];

        static List<WorkflowEdgeDto> ToEdges(WorkflowDefinition definition) => [.. (definition?.Edges ?? []).Select(e => new WorkflowEdgeDto
        {
            SourceStepId = e.SourceStepId,
            TargetStepId = e.TargetStepId,
            SourcePort = e.SourcePort,
            TargetPort = e.TargetPort,
            Label = e.Label,
            Order = e.Order,
            EdgeConfigJson = e.EdgeConfigJson,
        }).OrderBy(e => e.Order)];
    }
}
