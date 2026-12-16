using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Workflows.ValidateWorkflow;

/// <summary>
/// Checks a workflow with the rules a save applies, and saves nothing. Drafts (an AI's, or one the user is writing) are
/// checked with it before they are applied.
/// </summary>
public record ValidateWorkflowDefinitionQuery : IQuery<List<string>>
{
    /// <summary>The workflow as it would be created.</summary>
    public CreateWorkflowCommand Workflow { get; set; }
}

/// <summary>
/// Handles the check.
/// </summary>
public class ValidateWorkflowDefinitionQueryHandler : IInterceptable, IQueryHandler<ValidateWorkflowDefinitionQuery, List<string>>
{
    /// <inheritdoc/>
    public Task<Response<List<string>>> Handle(ValidateWorkflowDefinitionQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Response<List<string>>.Success(Check(request.Workflow)));

    /// <summary>
    /// The problems of a workflow: the validator of a create, which holds the definition rules an update applies too, and the
    /// cycle check the save handlers run.
    /// </summary>
    public static List<string> Check(CreateWorkflowCommand workflow)
    {
        if (workflow == null)
            return ["The workflow is missing."];

        var result = new CreateWorkflowCommandValidator().Validate(workflow);

        List<string> problems = [.. result.Errors.Select(e => e.ErrorMessage).Distinct()];

        if (!(workflow.Steps ?? []).ValidateDAG(workflow.Edges))
            problems.Add("Workflow contains circular dependencies. Steps must form a Directed Acyclic Graph (DAG).");

        return problems;
    }
}
