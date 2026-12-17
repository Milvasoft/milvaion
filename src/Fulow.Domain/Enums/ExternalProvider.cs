namespace Fulow.Domain.Enums;

/// <summary>
/// Where a user's (or role's) identity is owned. Local records are managed inside Fulow;
/// external records are provisioned from an identity provider and their identity fields are
/// owned there, not here.
/// </summary>
public enum ExternalProvider : byte
{
    /// <summary>
    /// Managed entirely inside Fulow: password is stored and verified locally.
    /// </summary>
    Local = 0,

    /// <summary>
    /// Federated through an OpenID Connect provider (e.g. Keycloak). The identity token is issued
    /// and validated externally; Fulow only keeps a shadow record.
    /// </summary>
    Oidc = 1,

    /// <summary>
    /// Authenticated by a direct LDAP/Active Directory bind. Fulow verifies the credentials
    /// against the directory and keeps a shadow record; no password is stored locally.
    /// </summary>
    Ldap = 2
}
