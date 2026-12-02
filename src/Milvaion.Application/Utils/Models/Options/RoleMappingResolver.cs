namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// Splits the roles an identity provider asserted into roles to mirror and local roles granted by explicit mappings.
/// </summary>
public static class RoleMappingResolver
{
    /// <summary>
    /// Keys are matched case-insensitively because environment variable names may be upper-cased by the deployment.
    /// </summary>
    public static (List<string> MirroredRoles, List<string> LocalRoles) Resolve(string rolePrefix, Dictionary<string, string> roleMappings, IEnumerable<string> assertedRoles)
    {
        var mappings = (roleMappings ?? []).ToLookup(mapping => mapping.Key, mapping => mapping.Value, StringComparer.OrdinalIgnoreCase);

        var asserted = (assertedRoles ?? []).Where(role => string.IsNullOrEmpty(rolePrefix) || role.StartsWith(rolePrefix, StringComparison.OrdinalIgnoreCase)).ToList();

        var mirrored = asserted.Where(role => !mappings.Contains(role)).ToList();

        var local = asserted.SelectMany(role => mappings[role])
                            .SelectMany(SplitRoles)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();

        return (mirrored, local);
    }

    /// <summary>The form the configuration files use.</summary>
    public static Dictionary<string, string> ToDictionary(IEnumerable<IdentityProviderRoleMapping> mappings)
        => (mappings ?? []).GroupBy(m => m.ProviderRole, StringComparer.OrdinalIgnoreCase)
                           .ToDictionary(g => g.Key, g => string.Join(',', g.SelectMany(m => m.LocalRoles ?? [])), StringComparer.OrdinalIgnoreCase);

    /// <summary>The form the panel edits.</summary>
    public static List<IdentityProviderRoleMapping> ToList(Dictionary<string, string> mappings)
        => [.. (mappings ?? []).Select(m => new IdentityProviderRoleMapping { ProviderRole = m.Key, LocalRoles = [.. SplitRoles(m.Value)] })];

    private static string[] SplitRoles(string value) => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
