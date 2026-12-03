namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// A project membership an identity provider grants: a project role in a project, or in every project (<c>*</c>).
/// </summary>
/// <param name="Project">Slug of the project, or <see cref="AllProjects"/>.</param>
/// <param name="Role">Name of the project role.</param>
public sealed record ProjectGrant(string Project, string Role)
{
    /// <summary>
    /// The slug that stands for every project.
    /// </summary>
    public const string AllProjects = "*";
}

/// <summary>
/// Splits the roles an identity provider asserted into roles to mirror and local roles granted by explicit mappings.
/// </summary>
public static class RoleMappingResolver
{
    /// <summary>
    /// Keys are matched case-insensitively because environment variable names may be upper-cased by the deployment.
    /// A role that is mapped to local roles or to projects is not mirrored.
    /// </summary>
    public static (List<string> MirroredRoles, List<string> LocalRoles) Resolve(string rolePrefix, Dictionary<string, string> roleMappings, IEnumerable<string> assertedRoles, Dictionary<string, string> projectMappings = null)
    {
        var mappings = (roleMappings ?? []).ToLookup(mapping => mapping.Key, mapping => mapping.Value, StringComparer.OrdinalIgnoreCase);
        var projectMapped = (projectMappings ?? []).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var asserted = Filter(rolePrefix, assertedRoles);

        var mirrored = asserted.Where(role => !mappings.Contains(role) && !projectMapped.Contains(role)).ToList();

        var local = asserted.SelectMany(role => mappings[role])
                            .SelectMany(Split)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();

        return (mirrored, local);
    }

    /// <summary>
    /// The project memberships the asserted roles grant. Entries are <c>slug:Role Name</c>; one without a colon is ignored.
    /// </summary>
    public static List<ProjectGrant> ResolveProjects(string rolePrefix, Dictionary<string, string> projectMappings, IEnumerable<string> assertedRoles)
    {
        var mappings = (projectMappings ?? []).ToLookup(mapping => mapping.Key, mapping => mapping.Value, StringComparer.OrdinalIgnoreCase);

        return [.. Filter(rolePrefix, assertedRoles).SelectMany(role => mappings[role])
                                                    .SelectMany(Split)
                                                    .Select(ParseGrant)
                                                    .Where(grant => grant is not null)
                                                    .DistinctBy(grant => (grant.Project.ToLowerInvariant(), grant.Role.ToLowerInvariant()))];
    }

    /// <summary>The form the configuration files use.</summary>
    public static Dictionary<string, string> ToDictionary(IEnumerable<IdentityProviderRoleMapping> mappings)
        => (mappings ?? []).Where(m => m.LocalRoles is { Count: > 0 })
                           .GroupBy(m => m.ProviderRole, StringComparer.OrdinalIgnoreCase)
                           .ToDictionary(g => g.Key, g => string.Join(',', g.SelectMany(m => m.LocalRoles ?? [])), StringComparer.OrdinalIgnoreCase);

    /// <summary>The project part in the form the configuration files use.</summary>
    public static Dictionary<string, string> ToProjectDictionary(IEnumerable<IdentityProviderRoleMapping> mappings)
        => (mappings ?? []).Where(m => m.Projects is { Count: > 0 })
                           .GroupBy(m => m.ProviderRole, StringComparer.OrdinalIgnoreCase)
                           .ToDictionary(g => g.Key, g => string.Join(',', g.SelectMany(m => m.Projects).Select(p => $"{p.Project?.Trim()}:{p.Role?.Trim()}")), StringComparer.OrdinalIgnoreCase);

    /// <summary>The form the panel edits.</summary>
    public static List<IdentityProviderRoleMapping> ToList(Dictionary<string, string> mappings, Dictionary<string, string> projectMappings = null)
    {
        var result = (mappings ?? []).Select(m => new IdentityProviderRoleMapping { ProviderRole = m.Key, LocalRoles = [.. Split(m.Value)] }).ToList();

        foreach (var (providerRole, value) in projectMappings ?? [])
        {
            var mapping = result.Find(m => string.Equals(m.ProviderRole, providerRole, StringComparison.OrdinalIgnoreCase));

            if (mapping is null)
                result.Add(mapping = new IdentityProviderRoleMapping { ProviderRole = providerRole });

            mapping.Projects = [.. Split(value).Select(ParseGrant).Where(g => g is not null).Select(g => new IdentityProviderProjectGrant { Project = g.Project, Role = g.Role })];
        }

        return result;
    }

    private static List<string> Filter(string rolePrefix, IEnumerable<string> assertedRoles)
        => [.. (assertedRoles ?? []).Where(role => string.IsNullOrEmpty(rolePrefix) || role.StartsWith(rolePrefix, StringComparison.OrdinalIgnoreCase))];

    private static ProjectGrant ParseGrant(string entry)
    {
        var separator = entry.IndexOf(':');

        if (separator <= 0 || separator == entry.Length - 1)
            return null;

        var project = entry[..separator].Trim().ToLowerInvariant();
        var role = entry[(separator + 1)..].Trim();

        return project.Length == 0 || role.Length == 0 ? null : new ProjectGrant(project, role);
    }

    private static string[] Split(string value) => (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
