using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A value kept between runs: a watermark, the last processed id, a counter. Jobs read and write it through the API
/// (<c>context.Kv</c> in the worker SDK), workflows with KV nodes and the <c>kv('key')</c> expression function.
/// </summary>
/// <remarks>
/// Every write raises <see cref="Version"/>, so a writer that read version 4 can ask to write only while it is still 4
/// (optimistic concurrency). An entry whose <see cref="ExpiresAt"/> has passed reads as missing and is removed by the
/// maintenance worker.
/// </remarks>
[Table(TableNames.KvEntries)]
[Index(nameof(ProjectId), nameof(Namespace), nameof(Key), IsUnique = true)]
[Index(nameof(ExpiresAt))]
public class KvEntry : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project. A key is unique within a namespace of a project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Group of keys, <c>default</c> unless one is given. Lower case.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Namespace { get; set; }

    /// <summary>
    /// The key. Case-sensitive.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string Key { get; set; }

    /// <summary>
    /// The value as JSON: a text, a number, true or false, an object, an array or null.
    /// </summary>
    [Required]
    [Column(TypeName = "jsonb")]
    public string Value { get; set; }

    /// <summary>
    /// JSON type of the value, so lists can show and filter it without reading the value.
    /// </summary>
    public KvValueType ValueType { get; set; }

    /// <summary>
    /// Size of the value in bytes (UTF-8).
    /// </summary>
    public int Size { get; set; }

    /// <summary>
    /// When the entry expires; null when it does not.
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// Raised by every write, from 1.
    /// </summary>
    public long Version { get; set; }

    /// <summary>
    /// Who wrote the value last: a user name, an API key name or <c>workflow:&lt;name&gt;</c>.
    /// </summary>
    [MaxLength(200)]
    public string UpdatedBy { get; set; }
}
