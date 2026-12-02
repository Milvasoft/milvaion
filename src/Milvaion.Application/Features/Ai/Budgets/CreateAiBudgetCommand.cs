using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// Creates an AI budget in the current project.
/// </summary>
public record CreateAiBudgetCommand : AiBudgetFields, ICommand<Guid>;

/// <summary>
/// Budget creation validations.
/// </summary>
public sealed class CreateAiBudgetCommandValidator : AiBudgetFieldsValidator<CreateAiBudgetCommand>;

/// <summary>
/// Handles budget creation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateAiBudget)]
public record CreateAiBudgetCommandHandler(IMilvaionRepositoryBase<AiBudget> BudgetRepository,
                                           IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                           IProjectContext ProjectContext) : IInterceptable, ICommandHandler<CreateAiBudgetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateAiBudgetCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating an AI budget.");

        if (request.WorkflowId is { } workflowId && !await WorkflowRepository.AnyAsync(w => w.Id == workflowId, cancellationToken: cancellationToken))
            return Response<Guid>.Error(default, "Workflow not found.");

        var budget = new AiBudget { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId };

        request.ApplyTo(budget);

        await BudgetRepository.AddAsync(budget, cancellationToken);

        return Response<Guid>.Success(budget.Id);
    }
}
