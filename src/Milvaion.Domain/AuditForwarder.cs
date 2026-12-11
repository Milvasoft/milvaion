using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A destination the audit log is forwarded to, such as a SIEM. Forwarders are global: they carry the activity of every project.
/// </summary>
/// <remarks>
/// Delivery follows the tamper-evident chain of the audit log: <see cref="LastForwardedChainIndex"/> is the last sealed row
/// the destination accepted. A failed batch leaves it where it was, so nothing is lost while the destination is down.
/// </remarks>
[Table(TableNames.AuditForwarders)]
[Index(nameof(NormalizedName), IsUnique = true)]
public class AuditForwarder : AuditableEntity<Guid>
{
    /// <summary>
    /// How the log is delivered.
    /// </summary>
    public AuditForwarderType Type { get; set; }

    /// <summary>
    /// Name shown in the panel.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// Lower-case name, unique.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string NormalizedName { get; set; }

    /// <summary>
    /// Whether the log is delivered.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Settings of the type, with its secrets, encrypted.
    /// </summary>
    [Required]
    public string EncryptedSettings { get; set; }

    /// <summary>
    /// Id of the key the settings are encrypted with.
    /// </summary>
    [Required]
    [MaxLength(16)]
    public string KeyId { get; set; }

    /// <summary>
    /// Chain index of the last row the destination accepted. Rows after it are delivered next.
    /// </summary>
    public long LastForwardedChainIndex { get; set; }

    /// <summary>
    /// When a batch was last delivered.
    /// </summary>
    public DateTimeOffset? LastSuccessAt { get; set; }

    /// <summary>
    /// When delivery was last tried.
    /// </summary>
    public DateTimeOffset? LastAttemptAt { get; set; }

    /// <summary>
    /// Why the last attempt failed. Null after a success.
    /// </summary>
    [MaxLength(500)]
    public string LastError { get; set; }

    /// <summary>
    /// Failed attempts in a row; drives the back-off.
    /// </summary>
    public int ConsecutiveFailures { get; set; }
}
