using FluentValidation;

namespace Milvaion.Application.Features.Ai.Budgets;

/// <summary>
/// The fields of a budget.
/// </summary>
public abstract record AiBudgetFields
{
    /// <summary>Name of the budget.</summary>
    public string Name { get; set; }

    /// <summary>The workflow it covers, or null for the whole project.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>How often it starts again.</summary>
    public AiBudgetPeriod Period { get; set; } = AiBudgetPeriod.Monthly;

    /// <summary>The limit, in the currency the connection prices are in.</summary>
    public decimal Limit { get; set; }

    /// <summary>What happens when the limit is reached.</summary>
    public AiBudgetAction Action { get; set; }

    /// <summary>Whether it is in force.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Writes the fields to <paramref name="budget"/>. A change of what is measured lets the alert of this period be sent again.
    /// </summary>
    public void ApplyTo(AiBudget budget)
    {
        if (budget.Limit != Limit || budget.Period != Period || budget.WorkflowId != WorkflowId)
            budget.LastAlertedPeriodStart = null;

        budget.Name = Name.Trim();
        budget.WorkflowId = WorkflowId;
        budget.Period = Period;
        budget.Limit = Limit;
        budget.Action = Action;
        budget.IsEnabled = IsEnabled;
    }
}

/// <summary>
/// Validations shared by create and update.
/// </summary>
public abstract class AiBudgetFieldsValidator<T> : AbstractValidator<T> where T : AiBudgetFields
{
    ///<inheritdoc cref="AiBudgetFieldsValidator{T}"/>
    protected AiBudgetFieldsValidator()
    {
        RuleFor(b => b.Name).NotEmpty().WithMessage("Name is required.").MaximumLength(100).WithMessage("Name must be at most 100 characters.");
        RuleFor(b => b.Limit).GreaterThan(0).WithMessage("Limit must be greater than zero.").LessThan(1_000_000_000_000m).WithMessage("Limit is too large.");
        RuleFor(b => b.Period).IsInEnum().WithMessage("Period is not valid.");
        RuleFor(b => b.Action).IsInEnum().WithMessage("Action is not valid.");
    }
}
