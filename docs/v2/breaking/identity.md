# Breaking changes: identity

- **Stored roles follow the provider.** The stored roles of LDAP and OIDC users are replaced when they sign in (for OIDC, when their claims are resolved, at most every five minutes). Before, they were set when the user was first created and never updated. OIDC permissions always followed the token and still do; approvals check the stored roles.
- **LDAP sessions end with the provider.** When the directory is disabled or removed, its users can no longer renew their session.
- **OIDC tokens without a subject are rejected** with 401. Before, they were accepted without any Milvaion permissions being resolved, and kept the role claims in the token.
- **Custom code that implements `ILdapAuthenticator`** receives the LDAP options as the first argument.
- `GET /settings/public` gains `oidcProviders` and `ldap.name`. The `oidc` object stays and holds the first enabled provider.
- The migration adds the `IdentityProviders` table and the `IdentityProviderManagement.List` permission.
- `UserActivity` gains `CreateIdentityProvider` (41), `UpdateIdentityProvider` (42), `DeleteIdentityProvider` (43), `TestIdentityProvider` (44). Other streams append to the same enum, so the numbers are settled when the streams are merged.
- OIDC providers saved in the panel need an audience. Providers in the configuration files are not affected.
- **The panel channel is always on.** `InternalNotification:Enabled` and `SendOnlyInProduction` no longer switch it off, and every enabled alert is shown in the dashboard whatever its routes are.
- The HTTP clients of the Slack, Teams, Google Chat, Crewhall and Notifike channels no longer follow redirects and time out after 15 seconds.
- `UserActivity` also gains `CreateNotificationChannel` (45), `UpdateNotificationChannel` (46), `DeleteNotificationChannel` (47) and `TestNotificationChannel` (48), to be settled at merge like the ones above.
- **Approval links need a sign-in.** A signed-in user with one of the approver roles answers, unless the approval opts in to answers by the holder of the link (`ApprovalRecord.AllowLinkDecision`, off by default). The engine implements `IApprovalRecordStore`, with `ApproverRoles`, `ProjectId` and that flag; `ApprovalDecision.RespondedBy` says whether to record a user or the link.
- Alerts carry their project, and `ZombieOccurrenceDetected` is sent once per project instead of once for all.
- **The name of an OIDC request is the account's.** `Identity.Name` used to be the name claim of the token, which another account may have.
- **Mirrored roles belong to one provider** (`Role.ExternalOwner`). Roles mirrored before 2.0 belong to the provider named `Oidc` or `Ldap`.
- API key and user id claims in an OIDC token are removed. `ValidIssuers` of panel providers must be web addresses.
- Notification channels no longer contact link-local addresses. Channels of a project do not contact private ones unless `Alerting:AllowPrivateAddressesForProjectChannels` is on.
- The migration adds the `NotificationChannels` table and the `NotificationChannelManagement` permissions, which are project permissions. Global channels need a super admin.
