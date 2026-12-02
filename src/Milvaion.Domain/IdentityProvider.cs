using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvaion.Domain.JsonModels;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// An external identity provider (OIDC or LDAP/AD) configured from the panel. Providers in the configuration files are
/// not stored here; a row with the same name overrides them.
/// </summary>
/// <remarks>
/// The settings are encrypted with the key of the database secrets and bound to the id and type of the row, so settings
/// copied to another row no longer decrypt.
/// </remarks>
[Table(TableNames.IdentityProviders)]
[Index(nameof(NormalizedName), IsUnique = true)]
public class IdentityProvider : AuditableEntity<Guid>
{
    /// <summary>
    /// <see cref="ExternalProvider.Oidc"/> or <see cref="ExternalProvider.Ldap"/>. Fixed after creation.
    /// </summary>
    public ExternalProvider Type { get; set; }

    /// <summary>
    /// Name shown on the login page.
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
    /// Whether users can sign in through this provider.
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

    /// <summary>
    /// Local roles granted to the holders of a provider role or group.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<IdentityProviderRoleMapping> RoleMappings { get; set; } = [];
}
