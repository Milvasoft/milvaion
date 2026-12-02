using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// Replaces the settings of an AI budget.
/// </summary>
public record UpdateAiBudgetCommand : AiBudgetFields, ICommand<Guid>
{
    /// <summary>Id of the budget.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Budget update validations.
/// </summary>
public sealed class UpdateAiBudgetCommandValidator : AiBudgetFieldsValidator<UpdateAiBudgetCommand>
{
    ///<inheritdoc cref="UpdateAiBudgetCommandValidator"/>
    public UpdateAiBudgetCommandValidator() => RuleFor(b => b.Id).NotEmpty().WithMessage("Budget id is required.");
}

/// <summary>
/// Handles budget updates.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateAiBudget)]
public record UpdateAiBudgetCommandHandler(IMilvaionRepositoryBase<AiBudget> BudgetRepository,
                                           IMilvaionRepositoryBase<Workflow> WorkflowRepository) : IInterceptable, ICommandHandler<UpdateAiBudgetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateAiBudgetCommand request, CancellationToken cancellationToken)
    {
        var budget = await BudgetRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (budget is null)
            return Response<Guid>.Error(request.Id, "AI budget not found.");

        if (request.WorkflowId is { } workflowId && workflowId != budget.WorkflowId && !await WorkflowRepository.AnyAsync(w => w.Id == workflowId, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, "Workflow not found.");

        request.ApplyTo(budget);

        await BudgetRepository.UpdateAsync(budget, cancellationToken);

        return Response<Guid>.Success(budget.Id);
    }
}
