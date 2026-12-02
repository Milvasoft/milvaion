namespace Milvaion.Domain.JsonModels;

/// <summary>
/// Grants local roles to the holders of a role or group of an identity provider.
/// </summary>
public class IdentityProviderRoleMapping
{
    /// <summary>
    /// Role or group name as the provider sends it. Matched case-insensitively.
    /// </summary>
    public string ProviderRole { get; set; }

    /// <summary>
    /// Names of the local roles it grants.
    /// </summary>
    public List<string> LocalRoles { get; set; } = [];
}
