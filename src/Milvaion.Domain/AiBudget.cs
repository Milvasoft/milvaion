using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A spending limit for the AI calls of a project or of one of its workflows.
/// </summary>
[Table(TableNames.AiBudgets)]
[Index(nameof(ProjectId))]
public class AiBudget : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name of the budget.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// The workflow the budget covers. Null covers the whole project.
    /// </summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>
    /// How often the budget starts again.
    /// </summary>
    public AiBudgetPeriod Period { get; set; }

    /// <summary>
    /// The limit, in the currency the connection prices are in.
    /// </summary>
    [Precision(18, 6)]
    public decimal Limit { get; set; }

    /// <summary>
    /// What happens when the limit is reached.
    /// </summary>
    public AiBudgetAction Action { get; set; }

    /// <summary>
    /// Whether the budget is in force.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Start of the period an alert was last sent for, so that one is sent per period.
    /// </summary>
    public DateTime? LastAlertedPeriodStart { get; set; }
}
