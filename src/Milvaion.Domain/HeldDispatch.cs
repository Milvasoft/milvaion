using Microsoft.EntityFrameworkCore;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A run the execution gate keeps back: its occurrence is Queued and waits for a concurrency slot or a rate limit window.
/// The row holds the job as it was about to be sent (with run-time job data), so the release service can send exactly that.
/// </summary>
[Table("HeldDispatches")]
[Index(nameof(ReleaseAfter))]
[Index(nameof(Scope))]
[Index(nameof(GroupScope))]
public class HeldDispatch : IProjectScoped
{
    /// <summary>
    /// The occurrence that waits.
    /// </summary>
    [Key]
    public Guid OccurrenceId { get; set; }

    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The job of the occurrence.
    /// </summary>
    public Guid JobId { get; set; }

    /// <summary>
    /// The concurrency scope, see <see cref="JobOccurrence.ConcurrencyScope"/>.
    /// </summary>
    [MaxLength(600)]
    public string Scope { get; set; }

    /// <summary>
    /// The shared group, see <see cref="JobOccurrence.ConcurrencyGroup"/>.
    /// </summary>
    [MaxLength(150)]
    public string GroupScope { get; set; }

    /// <summary>
    /// The job's policy when it was held: round-robin runs take turns between keys when released.
    /// </summary>
    public Milvasoft.Milvaion.Sdk.Domain.Enums.ConcurrentExecutionPolicy Policy { get; set; }

    /// <summary>
    /// The job as it was about to be sent, as JSON.
    /// </summary>
    [Required]
    [Column(TypeName = "jsonb")]
    public string Job { get; set; }

    /// <summary>
    /// Why it waits, shown on the occurrence.
    /// </summary>
    [MaxLength(300)]
    public string Reason { get; set; }

    /// <summary>
    /// Not looked at again before this time (the end of a rate limit window). Concurrency waits use the hold time.
    /// </summary>
    public DateTime ReleaseAfter { get; set; }

    /// <summary>
    /// When it was held. Decides the order of release.
    /// </summary>
    public DateTime CreatedAt { get; set; }
}
