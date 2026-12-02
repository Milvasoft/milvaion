namespace Milvaion.Application.Dtos.AiBudgetDtos;

/// <summary>
/// A budget and how much of it is used in the current period.
/// </summary>
public class AiBudgetDto
{
    /// <summary>Id of the budget.</summary>
    public Guid Id { get; set; }

    /// <summary>Name of the budget.</summary>
    public string Name { get; set; }

    /// <summary>The workflow it covers, or null for the whole project.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>Name of that workflow.</summary>
    public string WorkflowName { get; set; }

    /// <summary>How often it starts again.</summary>
    public AiBudgetPeriod Period { get; set; }

    /// <summary>The limit.</summary>
    public decimal Limit { get; set; }

    /// <summary>What happens when the limit is reached.</summary>
    public AiBudgetAction Action { get; set; }

    /// <summary>Whether it is in force.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>Start of the current period (UTC).</summary>
    public DateTime PeriodStart { get; set; }

    /// <summary>Known cost in the current period.</summary>
    public decimal Spent { get; set; }

    /// <summary>Calls in the current period whose cost is unknown and therefore not in <see cref="Spent"/>.</summary>
    public int UnknownCostCalls { get; set; }
}
