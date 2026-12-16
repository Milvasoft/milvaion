using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A named rate limit of a project, for example <c>erp-api</c>: at most 600 units a minute. Jobs and workflow steps name
/// the limits they use and how many units a run spends; worker code can spend units too. A per-key limit counts each key
/// value apart, for example 100 a minute per customer.
/// </summary>
[Table("RateLimits")]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class RateLimit : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name the jobs, steps and workers refer to. Lower case, unique in the project.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// Units that may be spent in one window.
    /// </summary>
    public int Limit { get; set; }

    /// <summary>
    /// The window the units are counted in.
    /// </summary>
    public RateLimitWindow Window { get; set; } = RateLimitWindow.Minute;

    /// <summary>
    /// Whether each key value has its own budget. Without it every user of the limit shares one budget and keys are ignored.
    /// </summary>
    public bool PerKey { get; set; }

    /// <summary>
    /// What the limit protects.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }
}
