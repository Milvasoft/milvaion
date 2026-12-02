# Breaking changes: identity

- **LDAP roles follow the directory.** The roles of a directory user are replaced on every sign-in. Before, they were set when the user was first created and never updated, so roles assigned later or left groups stayed as they were.
- **LDAP sessions end with the provider.** When the directory is disabled or removed, its users can no longer renew their session.
- **OIDC tokens without a subject are rejected** with 401. Before, they were accepted without any Milvaion permissions being resolved, and kept the role claims in the token.
- **Custom code that implements `ILdapAuthenticator`** receives the LDAP options as the first argument.
- `GET /settings/public` gains `oidcProviders` and `ldap.name`. The `oidc` object stays and holds the first enabled provider.
- The migration adds the `IdentityProviders` table and the `IdentityProviderManagement.List` permission.
- `UserActivity` gains `CreateIdentityProvider` (41), `UpdateIdentityProvider` (42), `DeleteIdentityProvider` (43), `TestIdentityProvider` (44). Other streams append to the same enum, so the numbers are settled when the streams are merged.
- OIDC providers saved in the panel need an audience. Providers in the configuration files are not affected.
