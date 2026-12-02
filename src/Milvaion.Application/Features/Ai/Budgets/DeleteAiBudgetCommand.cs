using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// Deletes an AI budget. Recorded usage stays.
/// </summary>
public record DeleteAiBudgetCommand : ICommand<Guid>
{
    /// <summary>Id of the budget.</summary>
    public Guid BudgetId { get; set; }
}

/// <summary>
/// Budget deletion validations.
/// </summary>
public sealed class DeleteAiBudgetCommandValidator : AbstractValidator<DeleteAiBudgetCommand>
{
    ///<inheritdoc cref="DeleteAiBudgetCommandValidator"/>
    public DeleteAiBudgetCommandValidator() => RuleFor(b => b.BudgetId).NotEmpty().WithMessage("Budget id is required.");
}

/// <summary>
/// Handles budget deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteAiBudget)]
public record DeleteAiBudgetCommandHandler(IMilvaionRepositoryBase<AiBudget> BudgetRepository) : IInterceptable, ICommandHandler<DeleteAiBudgetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAiBudgetCommand request, CancellationToken cancellationToken)
    {
        var budget = await BudgetRepository.GetByIdAsync(request.BudgetId, cancellationToken: cancellationToken);

        if (budget is null)
            return Response<Guid>.Error(request.BudgetId, "AI budget not found.");

        await BudgetRepository.DeleteAsync(budget, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.BudgetId);
    }
}
