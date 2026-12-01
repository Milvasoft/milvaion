using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A secret value kept in the database, encrypted, that job data of the same project references with
/// <c>{{secret:name}}</c> (or <c>{{secret:db:name}}</c>).
/// </summary>
/// <remarks>
/// The value is encrypted with AES-GCM under the key configured in <c>MilvaionConfig:Secrets:Database:EncryptionKey</c>
/// and bound to the project and the name, so a row copied to another project or renamed no longer decrypts.
/// The plain value is never returned by the API; it is decrypted only when a job is sent to a worker.
/// </remarks>
[Table(TableNames.Secrets)]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class ProjectSecret : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project. Secret names are unique within a project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name used in references. Stored lower case, so references are case-insensitive.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// What the secret is for.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }

    /// <summary>
    /// The encrypted value: format version, nonce, tag and cipher text.
    /// </summary>
    [Required]
    public string EncryptedValue { get; set; }

    /// <summary>
    /// Short fingerprint of the key that encrypted the value, so a rotated or wrong key is reported clearly.
    /// </summary>
    [Required]
    [MaxLength(16)]
    public string KeyId { get; set; }
}
