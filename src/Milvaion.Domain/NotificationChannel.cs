using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A notification channel added in the panel. The channels in the configuration files are not stored here.
/// </summary>
/// <remarks>
/// Like the identity providers, the settings are encrypted with the key of the database secrets and bound to the row.
/// </remarks>
[Table(TableNames.NotificationChannels)]
[Index(nameof(NormalizedName), IsUnique = true)]
public class NotificationChannel : AuditableEntity<Guid>, IOptionalProjectScoped
{
    /// <summary>
    /// Project whose messages the channel carries. Null for every project. Fixed after creation.
    /// </summary>
    /// <remarks>
    /// Channels are managed for the whole installation, so the code that manages or reads them enters a system scope.
    /// </remarks>
    public int? ProjectId { get; set; }

    /// <summary>
    /// Fixed after creation.
    /// </summary>
    public NotificationChannelType Type { get; set; }

    /// <summary>
    /// Name that alert rules and approvals refer to.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// Lower-cased <see cref="Name"/>. Names are unique regardless of case.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string NormalizedName { get; set; }

    /// <summary>
    /// Whether messages are sent through it.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The encrypted settings, as JSON.
    /// </summary>
    [Required]
    public string EncryptedSettings { get; set; }

    /// <summary>
    /// Short fingerprint of the key that encrypted the settings.
    /// </summary>
    [Required]
    [MaxLength(16)]
    public string KeyId { get; set; }
}
