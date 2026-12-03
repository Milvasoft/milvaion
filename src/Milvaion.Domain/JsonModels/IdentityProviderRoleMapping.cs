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

    /// <summary>
    /// Project memberships it grants: a project role in a project. Replaced at every sign-in, like the roles.
    /// </summary>
    public List<IdentityProviderProjectGrant> Projects { get; set; } = [];
}

/// <summary>
/// A project membership granted by a provider role or group.
/// </summary>
public class IdentityProviderProjectGrant
{
    /// <summary>
    /// Slug of the project, or <c>*</c> for every project.
    /// </summary>
    public string Project { get; set; }

    /// <summary>
    /// Name of a role with the Project scope.
    /// </summary>
    public string Role { get; set; }
}
