using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.SecretDtos;

/// <summary>
/// A database secret as listed. The value is never returned.
/// </summary>
[Translate]
public class SecretListDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// Name used in references.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// What the secret is for.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// The reference to write in job data, for example <c>{{secret:smtp-password}}</c>.
    /// </summary>
    public string Reference { get; set; }

    /// <summary>
    /// Fingerprint of the key that encrypted the value.
    /// </summary>
    public string KeyId { get; set; }

    /// <summary>
    /// Who created and last changed the secret, and when.
    /// </summary>
    public AuditDto<Guid> AuditInfo { get; set; }

    /// <summary>
    /// Projection from the entity.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<ProjectSecret, SecretListDto>> Projection { get; } = s => new SecretListDto
    {
        Id = s.Id,
        Name = s.Name,
        Description = s.Description,
        Reference = "{{secret:" + s.Name + "}}",
        KeyId = s.KeyId,
        AuditInfo = new AuditDto<Guid>(s)
    };
}

/// <summary>
/// Whether database secrets can be used on this instance.
/// </summary>
public class SecretSettingsDto
{
    /// <summary>
    /// True when an encryption key is configured. Secrets cannot be created or used without one.
    /// </summary>
    public bool EncryptionConfigured { get; set; }

    /// <summary>
    /// Fingerprint of the current key, so values encrypted with an older key can be spotted.
    /// </summary>
    public string CurrentKeyId { get; set; }

    /// <summary>
    /// The providers consulted, in order, for a reference without a provider prefix.
    /// </summary>
    public List<string> ProviderOrder { get; set; }
}
