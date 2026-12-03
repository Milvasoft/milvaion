using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// One version of a connector a project imported. The built-in connectors are not stored.
/// </summary>
[Table(TableNames.Connectors)]
[Index(nameof(ProjectId), nameof(Key), nameof(Version), IsUnique = true)]
public class Connector : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name jobs and connections use. Never the key of a built-in connector.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Key { get; set; }

    /// <summary>
    /// Starts at 1 and goes up with every import under the same key. A version never changes.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Name shown to people.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string Name { get; set; }

    /// <summary>
    /// The actions and authentication schemes.
    /// </summary>
    [Required]
    [Column(TypeName = "jsonb")]
    public string Definition { get; set; }
}
