using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A shared concurrency group of a project, for example <c>erp-api</c> with at most 5 active runs. Jobs and workflows name
/// the group in their concurrency settings; their active runs count against its limit together.
/// </summary>
[Table("ConcurrencyLimits")]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class ConcurrencyLimit : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name the jobs and workflows refer to. Lower case, unique in the project.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// Runs of the group that may be active at once.
    /// </summary>
    public int MaxRuns { get; set; } = 1;

    /// <summary>
    /// What the group protects.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }
}
