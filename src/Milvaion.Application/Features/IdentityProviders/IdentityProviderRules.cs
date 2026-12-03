using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvasoft.Identity.Concrete.Options;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Rules shared by the identity provider commands. The checks return a message key, or null when there is nothing to report.
/// </summary>
public static partial class IdentityProviderRules
{
    /// <summary>Letters, digits, space, dot, dash and underscore; starts with a letter or digit.</summary>
    [GeneratedRegex(@"^[\p{L}\p{Nd}][\p{L}\p{Nd} ._-]{0,99}$")]
    public static partial Regex NamePattern();

    /// <summary>One host name or address: a separator would let the field name several servers.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9._:\-\[\]]{1,255}$")]
    private static partial Regex HostPattern();

    /// <summary>Validates the OIDC settings.</summary>
    public static string ValidateOidc(OidcProviderSettingsDto settings)
    {
        if (settings is null)
            return MessageKey.IdentityProviderSettingsRequired;

        if (!IsAllowedUrl(settings.Authority, settings.RequireHttpsMetadata))
            return MessageKey.IdentityProviderInvalidAuthority;

        if (!string.IsNullOrWhiteSpace(settings.MetadataAddress) && !IsAllowedUrl(settings.MetadataAddress, settings.RequireHttpsMetadata))
            return MessageKey.IdentityProviderInvalidAuthority;

        // Anything else could name the users of a directory, whose issuer is a host name.
        if (!new OidcOptions { ValidIssuers = settings.ValidIssuers }.GetValidIssuers().All(issuer => IsAllowedUrl(issuer, requireHttps: false)))
            return MessageKey.IdentityProviderInvalidIssuers;

        if (string.IsNullOrWhiteSpace(settings.ClientId))
            return MessageKey.IdentityProviderClientIdRequired;

        // Without one, a token the provider issued to any other application would sign its holder in.
        return string.IsNullOrWhiteSpace(settings.Audience) ? MessageKey.IdentityProviderAudienceRequired : null;
    }

    /// <summary>Validates the LDAP settings.</summary>
    public static string ValidateLdap(LdapProviderSettingsDto settings)
    {
        if (settings is null)
            return MessageKey.IdentityProviderSettingsRequired;

        if (!HostPattern().IsMatch(settings.Host?.Trim() ?? string.Empty))
            return MessageKey.IdentityProviderInvalidLdapHost;

        if (settings.Port is < 1 or > 65535)
            return MessageKey.IdentityProviderInvalidLdapPort;

        return IsTemplate(settings.UserDnFormat) && IsTemplate(settings.UserSearchFilter) ? null : MessageKey.IdentityProviderInvalidLdapFormat;
    }

    /// <summary>Validates the role mappings.</summary>
    public static string ValidateRoleMappings(List<IdentityProviderRoleMapping> mappings)
    {
        if (mappings is null)
            return null;

        // Local role names are joined with commas in the options.
        // A mapping grants local roles, project memberships or both. Names are joined with commas (and a project and its
        // role with a colon) in the options.
        var invalid = mappings.Exists(m => m is null
                                           || string.IsNullOrWhiteSpace(m.ProviderRole)
                                           || (m.LocalRoles is not { Count: > 0 } && m.Projects is not { Count: > 0 })
                                           || (m.LocalRoles ?? []).Exists(role => string.IsNullOrWhiteSpace(role) || role.Contains(','))
                                           || (m.Projects ?? []).Exists(p => p is null
                                                                             || string.IsNullOrWhiteSpace(p.Project)
                                                                             || string.IsNullOrWhiteSpace(p.Role)
                                                                             || p.Project.Contains(',') || p.Project.Contains(':')
                                                                             || p.Role.Contains(',')));

        if (invalid)
            return MessageKey.IdentityProviderInvalidRoleMapping;

        return mappings.DistinctBy(m => m.ProviderRole.Trim(), StringComparer.OrdinalIgnoreCase).Count() == mappings.Count ? null : MessageKey.IdentityProviderInvalidRoleMapping;
    }

    /// <summary>
    /// Checks an enabled provider against the others. Tokens are routed by issuer, so an issuer may belong to one provider
    /// only, and never to Milvaion's own tokens: taking those over would lock out password login.
    /// </summary>
    public static string FindConflict(ResolvedIdentityProvider candidate, IdentityProviderSnapshot current, string localIssuer)
    {
        if (!candidate.Enabled)
            return null;

        // As it will be after the save: a rename can switch a configuration provider on or off.
        var database = current.Providers.Where(p => !p.IsFromConfiguration && p.Id != candidate.Id).ToList();
        var names = database.Select(p => p.Name).Append(candidate.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var others = database.Where(p => p.IsUsable)
                             .Concat(current.Providers.Where(p => p.IsFromConfiguration && p.Enabled && !names.Contains(p.Name)))
                             .ToList();

        if (candidate.Type == ExternalProvider.Ldap)
            return others.Exists(p => p.Type == ExternalProvider.Ldap) ? MessageKey.IdentityProviderLdapAlreadyEnabled : null;

        if (candidate.Oidc.AcceptsIssuer(localIssuer))
            return MessageKey.IdentityProviderIssuerIsLocal;

        var issuers = candidate.Oidc.GetValidIssuers().Append(candidate.Oidc.Authority).ToList();

        return others.Exists(p => p.Type == ExternalProvider.Oidc && issuers.Exists(p.Oidc.AcceptsIssuer)) ? MessageKey.IdentityProviderIssuerInUse : null;
    }

    /// <summary>Trims the mappings for storage.</summary>
    public static List<IdentityProviderRoleMapping> Normalize(List<IdentityProviderRoleMapping> mappings)
        => [.. (mappings ?? []).Select(m => new IdentityProviderRoleMapping
        {
            ProviderRole = m.ProviderRole.Trim(),
            LocalRoles = [.. (m.LocalRoles ?? []).Select(r => r.Trim()).Distinct()],
            Projects = [.. (m.Projects ?? []).Select(p => new IdentityProviderProjectGrant { Project = p.Project.Trim().ToLowerInvariant(), Role = p.Role.Trim() })
                                             .DistinctBy(p => (p.Project, p.Role.ToLowerInvariant()))]
        })];

    /// <summary>
    /// Returns the first mapped role that does not exist with the right scope, or null: roles a mapping grants directly
    /// must be local instance roles, roles of project memberships must be project roles.
    /// </summary>
    public static async Task<string> FindUnknownLocalRoleAsync(IMilvaionRepositoryBase<Role> roleRepository, List<IdentityProviderRoleMapping> mappings, CancellationToken cancellationToken)
    {
        var wanted = mappings.SelectMany(m => m.LocalRoles ?? []).Distinct().ToList();
        var wantedProjectRoles = mappings.SelectMany(m => m.Projects ?? []).Select(p => p.Role).Distinct().ToList();

        if (wanted.Count == 0 && wantedProjectRoles.Count == 0)
            return null;

        var all = wanted.Concat(wantedProjectRoles).Distinct().ToList();

        var known = await roleRepository.GetAllAsync(condition: r => all.Contains(r.Name) && r.Provider == ExternalProvider.Local,
                                                     projection: r => new Role { Id = r.Id, Name = r.Name, Scope = r.Scope },
                                                     cancellationToken: cancellationToken);

        return wanted.Except(known.Where(r => r.Scope == RoleScope.Instance).Select(r => r.Name)).FirstOrDefault()
               ?? wantedProjectRoles.Except(known.Where(r => r.Scope == RoleScope.Project).Select(r => r.Name)).FirstOrDefault();
    }

    /// <summary>The issuer of Milvaion's own tokens. Null unless configured.</summary>
    public static string LocalIssuer(MilvaIdentityOptions options) => options?.Token?.TokenValidationParameters?.ValidIssuer;

    private static bool IsAllowedUrl(string value, bool requireHttps)
        => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || (!requireHttps && uri.Scheme == Uri.UriSchemeHttp))
           && string.IsNullOrEmpty(uri.UserInfo)
           && string.IsNullOrEmpty(uri.Fragment);

    // Empty falls back to the default; anything else must be a usable template with the user name in it.
    private static bool IsTemplate(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return true;

        try
        {
            return value.Contains("{0}") && string.Format(value, "x").Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
