using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A job or workflow created by an import, with where it came from. Importing the same source again finds the item here
/// and updates or skips it instead of creating a second one.
/// </summary>
[Table(TableNames.ImportedItems)]
[Index(nameof(ProjectId), nameof(Source), nameof(Kind), nameof(OriginalId), IsUnique = true)]
[Index(nameof(EntityId))]
public class ImportedItem : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The tool the item came from: n8n, kestra, crontab, kubernetes, hangfire, quartz or temporal.
    /// </summary>
    [Required]
    [MaxLength(32)]
    public string Source { get; set; }

    /// <summary>
    /// Job or Workflow.
    /// </summary>
    [Required]
    [MaxLength(16)]
    public string Kind { get; set; }

    /// <summary>
    /// Id of the item in the source tool, for example the n8n workflow id and node id, or the Hangfire recurring job id.
    /// </summary>
    [Required]
    [MaxLength(500)]
    public string OriginalId { get; set; }

    /// <summary>
    /// Id of the created job or workflow.
    /// </summary>
    public Guid EntityId { get; set; }

    /// <summary>
    /// Name of the item when it was imported.
    /// </summary>
    [MaxLength(300)]
    public string Name { get; set; }

    /// <summary>
    /// SHA-256 of what the import created. An import of the same content again changes nothing.
    /// </summary>
    [Required]
    [MaxLength(64)]
    public string ContentHash { get; set; }

    /// <summary>
    /// Plan status of the item when it was last imported: Converted or NeedsAttention.
    /// </summary>
    [MaxLength(32)]
    public string Status { get; set; }

    /// <summary>
    /// Version of the job or workflow the import left. When it is no longer the same, someone changed the item in
    /// Milvaion, and a later import leaves it alone.
    /// </summary>
    public int EntityVersion { get; set; }

    /// <summary>
    /// When it was last created or updated by an import.
    /// </summary>
    public DateTime ImportedAt { get; set; }
}
