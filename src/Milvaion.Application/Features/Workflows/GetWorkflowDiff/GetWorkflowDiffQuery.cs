using FluentValidation;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Workflows.GetWorkflowDiff;

/// <summary>
/// Compares two versions of a workflow.
/// </summary>
public record GetWorkflowDiffQuery : IQuery<WorkflowDiffDto>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// A version number, <c>published</c> (the default) or <c>draft</c>.
    /// </summary>
    public string From { get; set; }

    /// <summary>
    /// A version number, <c>published</c> or <c>draft</c> (the default).
    /// </summary>
    public string To { get; set; }
}

/// <summary>
/// Validator for <see cref="GetWorkflowDiffQuery"/>.
/// </summary>
public sealed class GetWorkflowDiffQueryValidator : AbstractValidator<GetWorkflowDiffQuery>
{
    /// <inheritdoc cref="GetWorkflowDiffQueryValidator"/>
    public GetWorkflowDiffQueryValidator() => RuleFor(x => x.WorkflowId).NotEmpty();
}

/// <summary>
/// Handles the comparison.
/// </summary>
public class GetWorkflowDiffQueryHandler(IMilvaionRepositoryBase<Workflow> workflowRepository) : IInterceptable, IQueryHandler<GetWorkflowDiffQuery, WorkflowDiffDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowDiffDto>> Handle(GetWorkflowDiffQuery request, CancellationToken cancellationToken)
    {
        var workflow = await workflowRepository.GetByIdAsync(request.WorkflowId, projection: Workflow.Projections.Detail, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<WorkflowDiffDto>.Error(default, "Workflow not found.");

        var from = WorkflowVersioning.Find(workflow, request.From);
        var to = WorkflowVersioning.Find(workflow, string.IsNullOrWhiteSpace(request.To) ? "draft" : request.To);

        if (from == null || to == null)
            return Response<WorkflowDiffDto>.Error(default, $"The workflow has no version '{(from == null ? request.From : request.To ?? "draft")}'.");

        return Response<WorkflowDiffDto>.Success(WorkflowDiff.Compare(from, to));
    }
}
