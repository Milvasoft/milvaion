using Fulow.Application.Dtos.WorkflowDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;

namespace Fulow.Application.Features.Workflows.GetWorkflowRunList;

/// <summary>
/// Handles workflow run list query.
/// </summary>
public class GetWorkflowRunListQueryHandler(IFulowRepositoryBase<WorkflowRun> runRepository) : IInterceptable, IListQueryHandler<GetWorkflowRunListQuery, WorkflowRunListDto>
{
    private readonly IFulowRepositoryBase<WorkflowRun> _runRepository = runRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<WorkflowRunListDto>> Handle(GetWorkflowRunListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<WorkflowRun, bool>> predicate = null;

        // The runs of a workflow are the ones it started. A run that carries the steps inside a ForEach or Try / catch step
        // (a child run with its own definition) belongs to the run of that step and is opened from it.
        if (request.WorkflowId.HasValue)
            predicate = r => r.WorkflowId == request.WorkflowId.Value && !(r.ParentRunId != null && r.TestDefinition != null);

        var response = await _runRepository.GetAllAsync(request, condition: predicate, projection: WorkflowRunListDto.Projection, cancellationToken: cancellationToken);

        return response;
    }
}
