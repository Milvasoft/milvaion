namespace Milvaion.Application.Interfaces;

/// <summary>
/// The identity providers in effect: those from the panel plus those in the configuration files. Cached in memory and
/// refreshed on every change, on every instance, so a change applies without a restart.
/// </summary>
public interface IIdentityProviderRegistry
{
    /// <summary>
    /// Returns the current providers.
    /// </summary>
    Task<IdentityProviderSnapshot> GetAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Drops the cached providers here and on the other instances. Call after a provider changed.
    /// </summary>
    Task InvalidateAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// A provider with its settings decrypted. Holds secrets: never return it from the API or log it.
/// </summary>
public sealed class ResolvedIdentityProvider
{
    /// <summary>Id of the row. Null for a provider from the configuration files.</summary>
    public Guid? Id { get; init; }

    /// <summary>Oidc or Ldap.</summary>
    public ExternalProvider Type { get; init; }

    /// <summary>Display name.</summary>
    public string Name { get; init; }

    /// <summary>Whether the provider is switched on.</summary>
    public bool Enabled { get; init; }

    /// <summary>Settings of an OIDC provider, including the role mappings.</summary>
    public OidcOptions Oidc { get; init; }

    /// <summary>Settings of an LDAP provider, including the role mappings.</summary>
    public LdapOptions Ldap { get; init; }

    /// <summary>Role mappings, in the form the panel edits.</summary>
    public IReadOnlyList<IdentityProviderRoleMapping> RoleMappings { get; init; } = [];

    /// <summary>True when the stored settings could not be decrypted, so the provider cannot be used.</summary>
    public bool SettingsUnreadable { get; init; }

    /// <summary>True for a configuration provider that a panel provider of the same name replaces.</summary>
    public bool Overridden { get; init; }

    /// <summary>True when the provider comes from the configuration files and is read-only in the panel.</summary>
    public bool IsFromConfiguration => Id is null;

    /// <summary>True when users can sign in through it.</summary>
    public bool IsUsable => Enabled && !Overridden && !SettingsUnreadable;
}

/// <summary>
/// The providers at one moment.
/// </summary>
public sealed class IdentityProviderSnapshot
{
    /// <summary>Name of the OIDC provider in the configuration files.</summary>
    public const string ConfigurationOidcName = "Oidc";

    /// <summary>Name of the LDAP provider in the configuration files.</summary>
    public const string ConfigurationLdapName = "Ldap";

    private IdentityProviderSnapshot(IReadOnlyList<ResolvedIdentityProvider> providers) => Providers = providers;

    /// <summary>Every provider, panel providers first.</summary>
    public IReadOnlyList<ResolvedIdentityProvider> Providers { get; }

    /// <summary>The OIDC providers users can sign in through.</summary>
    public IEnumerable<ResolvedIdentityProvider> UsableOidc => Providers.Where(p => p.IsUsable && p.Type == ExternalProvider.Oidc);

    /// <summary>The directory that verifies passwords, or null.</summary>
    public ResolvedIdentityProvider UsableLdap => Providers.FirstOrDefault(p => p.IsUsable && p.Type == ExternalProvider.Ldap);

    /// <summary>The OIDC provider that accepts tokens of <paramref name="issuer"/>, or null.</summary>
    public ResolvedIdentityProvider FindOidcByIssuer(string issuer)
        => string.IsNullOrEmpty(issuer) ? null : UsableOidc.FirstOrDefault(p => p.Oidc.AcceptsIssuer(issuer));

    /// <summary>
    /// Combines the panel providers with those in the configuration files. On the same name the panel provider wins, even
    /// when it is disabled.
    /// </summary>
    public static IdentityProviderSnapshot Build(AuthenticationOptions configuration, IEnumerable<ResolvedIdentityProvider> databaseProviders)
    {
        var providers = databaseProviders.ToList();
        var names = providers.Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (configuration?.Oidc is { } oidc && (oidc.Enabled || !string.IsNullOrWhiteSpace(oidc.Authority)))
        {
            providers.Add(new ResolvedIdentityProvider
            {
                Type = ExternalProvider.Oidc,
                Name = ConfigurationOidcName,
                Enabled = oidc.Enabled,
                Oidc = oidc,
                RoleMappings = RoleMappingResolver.ToList(oidc.RoleMappings, oidc.ProjectMappings),
                Overridden = names.Contains(ConfigurationOidcName)
            });
        }

        if (configuration?.Ldap is { } ldap && (ldap.Enabled || !string.IsNullOrWhiteSpace(ldap.Host)))
        {
            providers.Add(new ResolvedIdentityProvider
            {
                Type = ExternalProvider.Ldap,
                Name = ConfigurationLdapName,
                Enabled = ldap.Enabled,
                Ldap = ldap,
                RoleMappings = RoleMappingResolver.ToList(ldap.RoleMappings, ldap.ProjectMappings),
                Overridden = names.Contains(ConfigurationLdapName)
            });
        }

        return new IdentityProviderSnapshot(providers);
    }
}
