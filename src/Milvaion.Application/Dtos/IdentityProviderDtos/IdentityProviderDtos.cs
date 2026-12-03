using Milvasoft.Interception.Interceptors.Logging;
namespace Milvaion.Application.Dtos.IdentityProviderDtos;

/// <summary>
/// The identity providers and whether new ones can be saved.
/// </summary>
public class IdentityProviderListDto
{
    /// <summary>
    /// True when the server has an encryption key. Providers cannot be saved without one.
    /// </summary>
    public bool EncryptionConfigured { get; set; }

    /// <summary>
    /// Panel providers first, then the read-only ones from the configuration files.
    /// </summary>
    public List<IdentityProviderDto> Providers { get; set; } = [];
}

/// <summary>
/// An identity provider without its secrets.
/// </summary>
public class IdentityProviderDto
{
    /// <summary>Null for a provider from the configuration files.</summary>
    public Guid? Id { get; set; }

    /// <summary>Oidc or Ldap.</summary>
    public ExternalProvider Type { get; set; }

    /// <summary>Display name.</summary>
    public string Name { get; set; }

    /// <summary>Whether it is switched on.</summary>
    public bool Enabled { get; set; }

    /// <summary>True when it comes from the configuration files and cannot be changed here.</summary>
    public bool IsReadOnly { get; set; }

    /// <summary>True for a configuration provider replaced by a panel provider of the same name.</summary>
    public bool Overridden { get; set; }

    /// <summary>True when the stored settings cannot be decrypted with the configured keys.</summary>
    public bool SettingsUnreadable { get; set; }

    /// <summary>True when a client secret is stored.</summary>
    public bool HasClientSecret { get; set; }

    /// <summary>True when a bind password is stored.</summary>
    public bool HasBindPassword { get; set; }

    /// <summary>OIDC settings. The client secret is never filled.</summary>
    public OidcProviderSettingsDto Oidc { get; set; }

    /// <summary>LDAP settings. The bind password is never filled.</summary>
    public LdapProviderSettingsDto Ldap { get; set; }

    /// <summary>Local roles granted to provider roles or groups.</summary>
    public List<IdentityProviderRoleMapping> RoleMappings { get; set; } = [];

    /// <summary>
    /// Maps a provider, leaving the secrets out.
    /// </summary>
    public static IdentityProviderDto From(ResolvedIdentityProvider provider) => new()
    {
        Id = provider.Id,
        Type = provider.Type,
        Name = provider.Name,
        Enabled = provider.Enabled,
        IsReadOnly = provider.IsFromConfiguration,
        Overridden = provider.Overridden,
        SettingsUnreadable = provider.SettingsUnreadable,
        HasClientSecret = !string.IsNullOrEmpty(provider.Oidc?.ClientSecret),
        HasBindPassword = !string.IsNullOrEmpty(provider.Ldap?.BindPassword),
        Oidc = provider.Oidc is null ? null : OidcProviderSettingsDto.From(provider.Oidc),
        Ldap = provider.Ldap is null ? null : LdapProviderSettingsDto.From(provider.Ldap),
        RoleMappings = [.. provider.RoleMappings]
    };
}

/// <summary>
/// Result of a provider test. Holds nothing the provider answered.
/// </summary>
public class IdentityProviderTestResultDto
{
    /// <summary>True when no problem was found.</summary>
    public bool Success { get; set; }

    /// <summary>Name of the <see cref="IdentityProviderTestOutcome"/>.</summary>
    public string Outcome { get; set; }

    /// <summary>The outcome in words.</summary>
    public string Message { get; set; }
}

#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member

/// <summary>
/// OIDC settings as the panel edits them. See <see cref="OidcOptions"/> for what each one means.
/// </summary>
public class OidcProviderSettingsDto
{
    public string Authority { get; set; }
    public string MetadataAddress { get; set; }
    public string ValidIssuers { get; set; }
    public string Audience { get; set; }
    public string ClientId { get; set; }

    /// <summary>Write-only. Empty keeps the stored value.</summary>
    [LogMasked]
    public string ClientSecret { get; set; }
    public bool RequireHttpsMetadata { get; set; } = true;
    public bool EndProviderSession { get; set; } = true;
    public string NameClaim { get; set; }
    public string SubjectClaim { get; set; }
    public string RolesClaim { get; set; }
    public string RolePrefix { get; set; }

    /// <summary>Maps the options without the secret.</summary>
    public static OidcProviderSettingsDto From(OidcOptions options) => new()
    {
        Authority = options.Authority,
        MetadataAddress = options.MetadataAddress,
        ValidIssuers = options.ValidIssuers,
        Audience = options.Audience,
        ClientId = options.ClientId,
        RequireHttpsMetadata = options.RequireHttpsMetadata,
        EndProviderSession = options.EndProviderSession,
        NameClaim = options.NameClaim,
        SubjectClaim = options.SubjectClaim,
        RolesClaim = options.RolesClaim,
        RolePrefix = options.RolePrefix
    };

    /// <summary>Maps to options. A blank claim name falls back to its default, a blank secret to <paramref name="storedSecret"/>.</summary>
    public OidcOptions ToOptions(string storedSecret)
    {
        var defaults = new OidcOptions();

        return new OidcOptions
        {
            Authority = Authority?.Trim(),
            MetadataAddress = MetadataAddress?.Trim(),
            ValidIssuers = ValidIssuers?.Trim(),
            Audience = Audience?.Trim(),
            ClientId = ClientId?.Trim(),
            ClientSecret = string.IsNullOrEmpty(ClientSecret) ? storedSecret : ClientSecret,
            RequireHttpsMetadata = RequireHttpsMetadata,
            EndProviderSession = EndProviderSession,
            NameClaim = string.IsNullOrWhiteSpace(NameClaim) ? defaults.NameClaim : NameClaim.Trim(),
            SubjectClaim = string.IsNullOrWhiteSpace(SubjectClaim) ? defaults.SubjectClaim : SubjectClaim.Trim(),
            RolesClaim = string.IsNullOrWhiteSpace(RolesClaim) ? defaults.RolesClaim : RolesClaim.Trim(),
            RolePrefix = RolePrefix?.Trim()
        };
    }
}

/// <summary>
/// LDAP settings as the panel edits them. See <see cref="LdapOptions"/> for what each one means.
/// </summary>
public class LdapProviderSettingsDto
{
    public string Host { get; set; }
    public int Port { get; set; } = 636;
    public bool UseSsl { get; set; } = true;
    public string BaseDn { get; set; }
    public string BindDn { get; set; }

    /// <summary>Write-only. Empty keeps the stored value.</summary>
    [LogMasked]
    public string BindPassword { get; set; }
    public string UserDnFormat { get; set; }
    public string UserSearchFilter { get; set; }
    public string GroupMemberAttribute { get; set; }
    public string RolePrefix { get; set; }

    /// <summary>Maps the options without the secret.</summary>
    public static LdapProviderSettingsDto From(LdapOptions options) => new()
    {
        Host = options.Host,
        Port = options.Port,
        UseSsl = options.UseSsl,
        BaseDn = options.BaseDn,
        BindDn = options.BindDn,
        UserDnFormat = options.UserDnFormat,
        UserSearchFilter = options.UserSearchFilter,
        GroupMemberAttribute = options.GroupMemberAttribute,
        RolePrefix = options.RolePrefix
    };

    /// <summary>Maps to options. Without a service account there is no password to keep.</summary>
    public LdapOptions ToOptions(string storedPassword)
    {
        var defaults = new LdapOptions();
        var password = string.IsNullOrEmpty(BindPassword) ? storedPassword : BindPassword;

        return new LdapOptions
        {
            Host = Host?.Trim(),
            Port = Port,
            UseSsl = UseSsl,
            BaseDn = BaseDn?.Trim(),
            BindDn = BindDn?.Trim(),
            BindPassword = string.IsNullOrWhiteSpace(BindDn) ? null : password,
            UserDnFormat = UserDnFormat?.Trim(),
            UserSearchFilter = string.IsNullOrWhiteSpace(UserSearchFilter) ? defaults.UserSearchFilter : UserSearchFilter.Trim(),
            GroupMemberAttribute = string.IsNullOrWhiteSpace(GroupMemberAttribute) ? defaults.GroupMemberAttribute : GroupMemberAttribute.Trim(),
            RolePrefix = RolePrefix?.Trim()
        };
    }
}

#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
