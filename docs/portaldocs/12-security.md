---
id: security
title: Security
sidebar_position: 12
description: Security best practices and hardening guidelines for Fulow deployments.
---

# Security Guide

This guide covers security best practices for deploying and operating Fulow in production environments. All security configurations are managed through `appsettings.json`, environment variables, and infrastructure settings.

---

## Authentication Configuration

### JWT Token Settings

Configure token security in `appsettings.json`:

```json
{
  "Milvasoft": {
    "Identity": {
      "Token": {
        "UseUtcForDateTimes": true,
        "ExpirationMinute": 90,
        "TokenValidationParameters": {
          "ValidateIssuer": true,
          "ValidateAudience": true,
          "ValidIssuer": "https://your-domain.com",
          "ValidAudience": "fulow-clients"
        },
        "SecurityKeyType": 0,
        "SymmetricPublicKey": "your-256-bit-secret-key-here"
      }
    }
  }
}
```

#### Recommended Settings

| Setting | Development | Production |
|---------|-------------|------------|
| `ExpirationMinute` | 90 | 15-30 |
| `ValidateIssuer` | false | **true** |
| `ValidateAudience` | false | **true** |
| `SymmetricPublicKey` | Any | **Random 256-bit key** |

#### Generate a Secure Key

```bash
# PowerShell
[Convert]::ToBase64String((1..32 | ForEach-Object { Get-Random -Maximum 256 }))

# Linux/macOS
openssl rand -hex 32
```

> ⚠️ **Important:** Never commit your production JWT key to version control. Use environment variables instead.

### Token Expiration Behavior

Fulow handles token states with specific HTTP status codes:

| Status Code | Meaning | Client Action |
|-------------|---------|---------------|
| 401 | Invalid or missing token | Redirect to login |
| 419 | Token expired | Refresh token or re-login |
| 403 | Insufficient permissions | Show access denied |

---

## Required Configuration

No secret is shipped in `appsettings.json`. Set these through the environment (or a secret store) on every deployment:

| Variable | Purpose |
|----------|---------|
| `ConnectionStrings__DefaultConnectionString` | Database connection, including its password. |
| `Milvasoft__Identity__Token__SymmetricPublicKey` | Signing key for login tokens. |
| `FulowConfig__ApiKey__Secret` | Signing secret for api keys. |
| `FulowConfig__RabbitMQ__Username` / `FulowConfig__RabbitMQ__Password` | Broker credentials (default `guest`). |

If a signing key is not set the API still starts, but generates a random one for that process and logs a warning: sessions and api keys stop working at every restart, and replicas reject each other's tokens.

For the local `docker-compose` stack, copy `.env.example` to `.env`.

These are off unless you turn them on:

| Variable | Effect |
|----------|--------|
| `FulowConfig__Developer__EndpointsEnabled` | Registers the developer endpoints (database reset, seed, export). Everything but `database/init` requires super admin. |
| `FulowConfig__Developer__ApiDocsEnabled` | Serves the OpenAPI document and Scalar reference. |

Client addresses are only taken from `X-Forwarded-For` when the sending proxy is listed under `FulowConfig__ForwardedHeaders__KnownProxies__0` or `FulowConfig__ForwardedHeaders__KnownNetworks__0`. Login and token refresh are limited per client address by `FulowConfig__RateLimiting__LoginPermitPerMinute` (default 60, `0` disables); behind a proxy that is not listed, every client shares one limit. The first-run setup has its own limit, `FulowConfig__RateLimiting__SetupPermitPerMinute` (default 10).

---

## External Identity Providers (SSO)

In addition to local username/password login, Fulow can federate authentication to external identity providers. Two types are supported and both are **off by default**, so the application keeps its local login behavior until one is enabled:

- **OIDC (OpenID Connect)** — browser redirect single sign-on (for example Keycloak, Entra ID, Auth0).
- **LDAP / Active Directory** — the normal username/password form, with the password verified by a directory bind instead of the local hash.

Regardless of the provider, **identity is owned by the provider while permissions stay owned by Fulow**. On each sign-in Fulow keeps a *shadow* user record and mirrors the provider's groups as roles; an administrator then assigns the permission set of those roles inside Fulow. A group can only map to a role that provider owns: a group named after a local role, such as `SuperAdmin`, is ignored. Local roles are granted only through explicit role mappings.

There are two ways to configure providers:

| | In the panel | In configuration files |
|---|---|---|
| Where | **Settings → Single sign-on** | `FulowConfig:Authentication` |
| Takes effect | Immediately, on every instance | After a restart |
| How many | Any number of OIDC providers, one enabled LDAP directory | One OIDC provider and one LDAP directory |
| Secrets | Encrypted in the database, never shown again | In the configuration |

Both can be used together. A configured provider is listed in the panel as read-only under the name `Oidc` or `Ldap`. A panel provider with the same name **replaces** it, even while the panel provider is disabled.

**Password login for local users, including the root user, always works**, whatever state the providers are in.

### Managing Providers in the Panel

- The server needs the same encryption key as [database secrets](./30-secret-references.md): `FulowConfig__Secrets__Database__EncryptionKey`. If a key is removed, providers encrypted with it show as unreadable and cannot be used until they are saved again.
- **Only a super admin** (`App.SuperAdmin`) can add, change or delete a provider, because a provider decides who can sign in and with which roles. The `IdentityProviderManagement.List` permission allows viewing them. Api keys are refused.
- Client secrets and bind passwords are write-only. Leave the field empty to keep the stored value. The bind password has to be entered again when the LDAP host, port or SSL setting changes.
- Tokens are routed to a provider by their issuer, so an issuer can belong to one enabled provider only, and not to Fulow's own tokens.
- **Test** checks a saved provider before you enable it: for OIDC the discovery document, the issuer and the signing keys; for LDAP the connection, the service account and the search base. Only a super admin can run it. It times out after 10 seconds, does not follow redirects and reports a fixed outcome, never what the other side answered.
- Register `<dashboard address>/auth/callback` as the redirect URI and `<dashboard address>/login` as the post-logout redirect URI at the OIDC provider.
- Signing out of Fulow also ends the session at the provider, which then returns to the login page. Turn off **Sign out at the provider too** (`EndProviderSession: false` in the configuration) to keep users signed in there.
- The **audience** is required, so tokens the provider issued to other applications are refused. It stays optional for a provider in the configuration files; the panel shows a warning when it is empty there.
- Disabling or deleting an OIDC provider rejects its tokens at once. Users of an LDAP directory keep their current access token until it expires (`Milvasoft:Identity:Token:ExpirationMinute`, 90 minutes by default), but cannot renew it. Shorten that lifetime if disabling a directory has to take effect sooner. Open dashboard connections of the provider's users are closed within seconds. Instances that miss the change notification catch up within 30 seconds.
- A role mirrored from a group belongs to the provider it came from. A group of the same name at another provider does not get its permissions.
- The name a request runs under is the name of the Fulow account, never the one claimed in the token.
- Role mappings name existing local roles. A mapping to `SuperAdmin` makes every holder of that provider role a super admin.
- Directory users are tied to the LDAP host name they signed in through. Changing the host stops existing directory users from signing in until it is changed back.

### OIDC Configuration

```json
{
  "FulowConfig": {
    "Authentication": {
      "Oidc": {
        "Enabled": true,
        "Authority": "https://keycloak.example.com/realms/fulow",
        "MetadataAddress": "",
        "ValidIssuers": "",
        "Audience": "fulow-spa",
        "ClientId": "fulow-spa",
        "ClientSecret": "",
        "RequireHttpsMetadata": true,
        "NameClaim": "preferred_username",
        "SubjectClaim": "sub",
        "RolesClaim": "roles",
        "RolePrefix": ""
      }
    }
  }
}
```

| Setting | Description |
|---------|-------------|
| `Enabled` | Turns OIDC on. When true the login page shows a sign-in button for it. |
| `Authority` | Realm/issuer URL as the browser addresses it. Handed to the SPA and, unless `MetadataAddress` overrides it, used by the API for discovery. |
| `MetadataAddress` | Optional discovery document URL for when the API reaches the provider on a different host than the browser (e.g. a containerized API using `host.docker.internal`). |
| `ValidIssuers` | Optional comma-separated list of issuer values to accept when browser and API reach the provider on different hosts. |
| `Audience` | Expected token audience (usually the client id). Required in the panel. Empty in the configuration disables audience validation, so tokens issued to other applications are accepted. |
| `ClientId` | Public client id the SPA uses for the redirect (PKCE) flow. |
| `ClientSecret` | Optional secret for a confidential client. Not required to validate tokens. |
| `RequireHttpsMetadata` | Rejects non-HTTPS metadata/authority. Keep `true` outside local development. |
| `NameClaim` / `SubjectClaim` / `RolesClaim` | Claims used for the display name, the stable per-user identifier, and the user's roles/groups. |
| `RolePrefix` | Optional prefix filter: only roles starting with this value are provisioned. Empty takes them all. |
| `RoleMappings` | Explicit grants from a provider role to existing local roles, comma-separated, for example `RoleMappings__owner=SuperAdmin`. Only listed roles reach local roles. Unlisted provider roles are mirrored with an empty permission set. |

The SPA requests the `openid profile email offline_access` scopes and renews expired access tokens with the refresh token, so the client must be allowed `offline_access`. Fulow reads the user's identity from the **access token**, so it must carry the `NameClaim`, `SubjectClaim`, `RolesClaim` and `email` claims.

> ⚠️ **Important:** Never commit `ClientSecret` to version control. Use environment variables or a secret store.

### LDAP / Active Directory Configuration

```json
{
  "FulowConfig": {
    "Authentication": {
      "Ldap": {
        "Enabled": true,
        "Host": "ldap.example.com",
        "Port": 636,
        "UseSsl": true,
        "BaseDn": "dc=corp,dc=example,dc=com",
        "BindDn": "svc-fulow@corp.example.com",
        "BindPassword": "",
        "UserDnFormat": "{0}@corp.example.com",
        "UserSearchFilter": "(sAMAccountName={0})",
        "GroupMemberAttribute": "memberOf",
        "RolePrefix": "fulow"
      }
    }
  }
}
```

| Setting | Description |
|---------|-------------|
| `Enabled` | Turns directory login on. LDAP users sign in through the normal username/password form. |
| `Host` / `Port` | Directory server address. |
| `UseSsl` | Use LDAPS (typically port 636). **Credentials must never cross an unencrypted connection in production.** |
| `BaseDn` | Search base for user and group lookups. |
| `BindDn` / `BindPassword` | Optional service account used to look up the user entry and groups. Leave empty to bind directly as the user. |
| `UserDnFormat` | Template forming the bind DN from the username, e.g. `{0}@corp.example.com`. `{0}` is the submitted username. |
| `UserSearchFilter` | Filter to locate the user entry for group resolution. |
| `GroupMemberAttribute` | Attribute listing group memberships. |
| `RolePrefix` | Optional prefix filter for groups mapped into Fulow roles. |
| `RoleMappings` | Explicit grants from a directory group to existing local roles, as for OIDC. |

> ⚠️ **Important:** Always enable `UseSsl` in production so credentials are never sent over an unencrypted connection. Store `BindPassword` in an environment variable, never in source control.

### Inactive External User Cleanup

Externally provisioned users who have not signed in for `InactiveUserRetentionDays` (default `90`) are pruned automatically; local users are never touched. Set the value to `0` to disable pruning.

```json
{
  "FulowConfig": {
    "Authentication": {
      "InactiveUserRetentionDays": 90
    }
  }
}
```

### Managing External Users and Roles

Because identity is owned by the provider, some fields are read-only in Fulow for external records:

- **External users** — name, email, username, password and role membership are owned by the provider. Only Fulow-owned fields (notification preferences and the lock) are editable; changes to the provider-owned fields are ignored.
- **External roles** — the name mirrors the provider group and cannot be renamed here, but the **permission set is assigned in Fulow**.
- **Change password** is rejected for external users: their password lives with the identity provider.

**Deleting an external user does not block them.** The provider still vouches for them, so the next sign-in creates the account again, also when the deleted account was locked. To keep somebody out, disable them at the provider, or **lock** the user in Fulow (**User Management**, edit the user; `lockout` in the API):

- The lock of an external user lasts until it is removed. (For local users, `lockout` is temporary, see the lockout settings below.)
- An OIDC user's requests are refused within about 10 seconds.
- An LDAP user cannot sign in or renew the session. Their current access token works until it expires, as when the directory is disabled.
- Their open dashboard connections are closed within seconds.
- The removal of inactive users (`InactiveUserRetentionDays`) skips locked users.

The stored roles of external users are updated when they sign in, so leaving a group takes its permissions away at the next sign-in.

Changing what a role grants (its permission set) or deleting a role takes effect for external users immediately, without waiting for their session to expire.

---

## Approval Links

Approval messages can carry links that open an approval.

- **Answering needs a sign-in.** A link only opens the approval. The user has to sign in and hold one of the approval's approver roles, for the whole installation or in the project of the approval. Super admins are no exception, and with no approver roles nobody can answer through a link. Approving and rejecting follow the same rule, and the answer is recorded with the user. Before the sign-in the page shows nothing about the approval.
- **An approval can opt in to answers without a sign-in.** It is off by default. Then whoever holds a link can answer, so send links only to channels whose members may do so. The answer is recorded as `link`, with the channel and the address the message was sent to, and not with a person.
- The client address is recorded in both cases.
- A link is signed, works once, and expires with the approval. Only an answer uses it up: opening it, signing in, or a user without the role does not.
- Nothing is answered until **Approve** or **Reject** is pressed, so link previews and mail scanners that fetch the address change nothing.
- An approval that needs a form is approved in Fulow. It can be rejected through a link.
- Links are signed with a key derived from `FulowConfig__ApiKey__Secret`. Changing that secret invalidates links that were already sent.
- `FulowConfig__Alerting__FulowAppUrl` must be set, otherwise no links are created.
- The confirmation page shares the rate limit of the login page.

---

## Password Security

### Password Policy Configuration

Configure password requirements in `appsettings.json`:

```json
{
  "Milvasoft": {
    "Identity": {
      "Password": {
        "RequiredLength": 8,
        "RequiredUniqueChars": 2,
        "RequireNonAlphanumeric": true,
        "RequireLowercase": true,
        "RequireUppercase": true,
        "RequireDigit": true
      }
    }
  }
}
```

#### Recommended Values

| Setting | Minimum | High Security |
|---------|---------|---------------|
| `RequiredLength` | 8 | 12+ |
| `RequiredUniqueChars` | 2 | 4 |

Passwords are hashed with PBKDF2-SHA512 and 210,000 iterations (the Milvasoft library default). Leave `Hasher:IterationCount` unset so this default applies; hashes created with older, weaker settings still verify and are upgraded on the user's next successful login.

### Account Lockout Protection

Protect against brute-force attacks:

```json
{
  "Milvasoft": {
    "Identity": {
      "Lockout": {
        "AllowedForNewUsers": true,
        "MaxFailedAccessAttempts": 5,
        "DefaultLockoutTimeSpan": 15
      }
    }
  }
}
```

**Behavior:**
- After 5 failed attempts → Account locked for 15 minutes
- Lockout duration shown to user
- Successful login resets the counter

---

## Two-Step Sign-In

Local users can protect their account with a code from an authenticator app (TOTP: Google Authenticator, Microsoft Authenticator, 1Password and others). Each user turns it on under **Profile → Two-step sign-in**: enter the password, scan the QR code, enter the first code, and save the 10 recovery codes.

- After that, signing in asks for the password and then for a code. A code works once. A recovery code works in its place, also once.
- Wrong codes count towards the [account lockout](#account-lockout-protection), for the root user too.
- Turning it off and making new recovery codes need the password and a code.
- The secret of the app is encrypted with `FulowConfig:Secrets:Database:EncryptionKey`. Without that key two-step sign-in cannot be turned on. If the key is lost, users sign in with a recovery code.
- API keys are not affected: they replace the sign-in of scripts and the CLI. A script that signs in with a user name and password needs an API key once that user has turned two-step sign-in on.
- Users of an identity provider (OIDC or LDAP) do not have this setting. Turn on multi-factor sign-in at the OIDC provider. An LDAP sign-in checks the password only.

**A user lost the app and the recovery codes.** Somebody with `UserManagement.Update` opens the user under **Settings → Users** and chooses **Reset two-step sign-in**. The user's sessions end, and the password alone is enough to sign in. Only a super admin can do this for a super admin. If nobody can sign in any more, turn it off in the database:

```sql
UPDATE "Users" SET "TwoFactorEnabled" = FALSE, "TwoFactorSecret" = NULL WHERE "UserName" = 'rootuser';
```

Turning it on or off, new recovery codes and resets are written to the activity log.

---

## Infrastructure Security

### PostgreSQL

#### Secure Connection String

```json
{
  "ConnectionStrings": {
    "DefaultConnectionString": "Host=postgres;Port=5432;Database=FulowDb;Username=fulow_app;Password=SECURE_PASSWORD;SSL Mode=Require;Trust Server Certificate=false;Pooling=true;Maximum Pool Size=100"
  }
}
```

#### Best Practices

| Practice | Implementation |
|----------|----------------|
| Dedicated user | Create `fulow_app` with minimum required permissions |
| SSL/TLS | Enable `SSL Mode=Require` |
| Network isolation | Use private network, no public IP |
| Connection limits | Set `Maximum Pool Size` appropriately |

#### Database User Permissions

```sql
-- Create application user with minimal permissions
CREATE USER fulow_app WITH PASSWORD 'secure_password';

-- Grant only necessary permissions
GRANT CONNECT ON DATABASE FulowDb TO fulow_app;
GRANT USAGE ON SCHEMA public TO fulow_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO fulow_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO fulow_app;

-- For migrations (use a separate admin user)
CREATE USER fulow_admin WITH PASSWORD 'admin_password';
GRANT CREATE ON SCHEMA public TO fulow_admin;
```

### Redis

#### API Configuration

```json
{
  "FulowConfig": {
    "Redis": {
      "ConnectionString": "redis:6379,ssl=true",
      "Password": "STRONG_REDIS_PASSWORD",
      "Database": 0,
      "ConnectTimeout": 5000,
      "SyncTimeout": 5000
    }
  }
}
```

#### Worker Configuration

```json
{
  "Worker": {
    "Redis": {
      "ConnectionString": "redis:6379",
      "Password": "SAME_REDIS_PASSWORD",
      "Database": 0,
      "CancellationChannel": "Fulow:JobScheduler:cancellation_channel"
    }
  }
}
```

#### A Separate Redis User for Workers

Workers use Redis for one thing: they subscribe to the cancellation channel. They never read or write keys. The API's
password, on the other hand, can read everything under the key prefix, including the job schedule and the api key
cache. Do not give workers that password. Give them their own Redis user (Redis 6 or later) that can only ping and
subscribe:

```bash
# redis.conf, or ACL SETUSER at runtime
user fulow-api on >API_PASSWORD ~Fulow:JobScheduler:* &Fulow:JobScheduler:* +@all
user fulow-worker on >WORKER_PASSWORD resetkeys resetchannels &Fulow:JobScheduler:*cancellation_channel -@all +ping +subscribe +psubscribe +unsubscribe +punsubscribe +hello +auth +client|setname +client|setinfo
```

Replace `Fulow:JobScheduler:` with your `KeyPrefix`, and point the workers at the new user, for example
`"ConnectionString": "redis:6379,user=fulow-worker,password=WORKER_PASSWORD"`.

A worker that holds only this user cannot read schedules or api keys, even if the worker host is compromised. This
does not need any change in Fulow or in the worker SDKs.

#### Redis Server Hardening

```bash
# redis.conf
requirepass YOUR_STRONG_PASSWORD
bind 127.0.0.1  # Or private network IP only
protected-mode yes
rename-command FLUSHALL ""
rename-command FLUSHDB ""
rename-command DEBUG ""
```

### RabbitMQ

#### API Configuration

```json
{
  "FulowConfig": {
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "fulow_producer",
      "Password": "SECURE_RABBITMQ_PASSWORD",
      "VirtualHost": "/fulow"
    }
  }
}
```

#### Worker Configuration

```json
{
  "Worker": {
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "fulow_consumer",
      "Password": "SECURE_RABBITMQ_PASSWORD",
      "VirtualHost": "/fulow"
    }
  }
}
```

#### Virtual Host Isolation

Create a dedicated virtual host for Fulow:

```bash
# Create virtual host
rabbitmqctl add_vhost /fulow

# Create users with specific permissions
rabbitmqctl add_user fulow_producer SECURE_PASSWORD
rabbitmqctl set_permissions -p /fulow fulow_producer ".*" ".*" ".*"

rabbitmqctl add_user fulow_consumer SECURE_PASSWORD
rabbitmqctl set_permissions -p /fulow fulow_consumer ".*" ".*" ".*"

# Remove default guest user
rabbitmqctl delete_user guest
```

#### Disable Management UI in Production

```bash
# Disable management plugin entirely
rabbitmq-plugins disable rabbitmq_management

# Or restrict via environment variable
RABBITMQ_MANAGEMENT_LISTENER_IP=127.0.0.1
```

---

## Secrets Management

This section covers Fulow's own settings. For credentials that jobs need (SMTP passwords, API tokens), do not write them into job data: use [secret references](./30-secret-references.md) such as `{{secret:smtp-password}}`, which are resolved from environment variables, configuration, HashiCorp Vault or Azure Key Vault only when the job is sent to a worker.

### Environment Variables

Override sensitive configuration with environment variables:

```yaml
# docker-compose.yml
services:
  fulow-api:
    environment:
      - ConnectionStrings__DefaultConnectionString=Host=postgres;...;Password=${DB_PASSWORD}
      - Milvasoft__Identity__Token__SymmetricPublicKey=${JWT_SECRET}
      - FulowConfig__Redis__Password=${REDIS_PASSWORD}
      - FulowConfig__RabbitMQ__Password=${RABBITMQ_PASSWORD}
      - FULOW_ROOT_PASSWORD=${ROOT_PASSWORD}

  worker:
    environment:
      - Worker__Redis__Password=${REDIS_PASSWORD}
      - Worker__RabbitMQ__Password=${RABBITMQ_PASSWORD}
```

### Docker Secrets

For Docker Swarm deployments:

```yaml
services:
  fulow-api:
    secrets:
      - db_password
      - jwt_secret
      - redis_password
      - rabbitmq_password

secrets:
  db_password:
    file: ./secrets/db_password.txt
  jwt_secret:
    file: ./secrets/jwt_secret.txt
  redis_password:
    file: ./secrets/redis_password.txt
  rabbitmq_password:
    file: ./secrets/rabbitmq_password.txt
```

### Kubernetes Secrets

```yaml
apiVersion: v1
kind: Secret
metadata:
  name: fulow-secrets
  namespace: fulow
type: Opaque
stringData:
  db-password: "your-secure-db-password"
  jwt-secret: "your-256-bit-jwt-secret"
  redis-password: "your-redis-password"
  rabbitmq-password: "your-rabbitmq-password"
```

Reference in deployment:

```yaml
env:
  - name: FulowConfig__Redis__Password
    valueFrom:
      secretKeyRef:
        name: fulow-secrets
        key: redis-password
```

---

## Logging Security

### Log Level Configuration

Reduce sensitive information in logs for production:

```json
{
  "Serilog": {
    "MinimumLevel": {
      "Default": "Information",
      "Override": {
        "Microsoft.AspNetCore.Authentication": "Warning",
        "Microsoft.AspNetCore.Authorization": "Warning",
        "Microsoft.EntityFrameworkCore.Database.Command": "Warning"
      }
    }
  }
}
```

### Seq Log Server Security

```yaml
# docker-compose.yml
seq:
  environment:
    - SEQ_FIRSTRUN_ADMINPASSWORD=${SEQ_ADMIN_PASSWORD}
    - ACCEPT_EULA=Y
```

> ⚠️ **Important:** Change the Seq admin password immediately after first deployment.

---

## Worker Security

### Resource Limits

Prevent resource exhaustion attacks:

```yaml
# docker-compose.yml
worker:
  deploy:
    resources:
      limits:
        cpus: '2'
        memory: 2048M
      reservations:
        cpus: '0.5'
        memory: 512M
```

### Worker Configuration

```json
{
  "Worker": {
    "WorkerId": "worker-01",
    "MaxParallelJobs": 32,
    "ExecutionTimeoutSeconds": 300
  }
}
```

| Setting | Description | Security Impact |
|---------|-------------|-----------------|
| `MaxParallelJobs` | Limit concurrent executions | Prevents resource exhaustion |
| `ExecutionTimeoutSeconds` | Kill long-running jobs | Prevents hung processes |

---

## Network Security

### Metrics, CORS and Security Headers

- **`/api/metrics`** is anonymous for Prometheus, so it answers only `FulowConfig:OpenTelemetry:ScrapeAllowedNetworks` (loopback and private ranges by default) and never a request that came through a reverse proxy. See [OpenTelemetry](./06-configuration.md#opentelemetry).
- **CORS** allows no other origin by default (`Cors:DefaultPolicy: SameOrigin`). List the origins of a browser app that needs the API instead of using `AllowAll`.
- **Security headers** (`nosniff`, `X-Frame-Options: DENY`, `frame-ancestors 'none'`, `Referrer-Policy: no-referrer`) are on every response. A full Content-Security-Policy and HSTS are left to your reverse proxy, which knows your domain and TLS setup.
- **One credential per request.** A request that carries both a bearer token and an `X-ApiKey` is refused with 400, because the two callers' permissions would otherwise be merged.

### Reverse Proxy Configuration (nginx)

```nginx
server {
    listen 443 ssl http2;
    server_name fulow.your-domain.com;

    ssl_certificate /etc/ssl/certs/fulow.crt;
    ssl_certificate_key /etc/ssl/private/fulow.key;
    ssl_protocols TLSv1.2 TLSv1.3;
    ssl_ciphers ECDHE-ECDSA-AES128-GCM-SHA256:ECDHE-RSA-AES128-GCM-SHA256;
    ssl_prefer_server_ciphers off;

    # Security headers
    add_header X-Content-Type-Options "nosniff" always;
    add_header X-Frame-Options "SAMEORIGIN" always;
    add_header X-XSS-Protection "1; mode=block" always;
    add_header Referrer-Policy "strict-origin-when-cross-origin" always;
    add_header Strict-Transport-Security "max-age=31536000; includeSubDomains" always;

    location / {
        proxy_pass http://fulow-api:5000;
        proxy_http_version 1.1;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection "upgrade";
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
    }
}
```

### Firewall Rules

Only expose necessary ports:

| Service | Port | Exposure |
|---------|------|----------|
| Fulow API | 5000 | Via reverse proxy only |
| PostgreSQL | 5432 | Private network only |
| Redis | 6379 | Private network only |
| RabbitMQ | 5672 | Private network only |
| RabbitMQ Management | 15672 | Disabled or internal only |
| Seq | 5341 | Internal only |

---

## Security Checklist

### Pre-Production

- [ ] Change all default passwords (PostgreSQL, Redis, RabbitMQ, Seq)
- [ ] Generate new JWT signing key (256-bit random)
- [ ] Enable SSL/TLS for database connections
- [ ] Set strong password policies
- [ ] Configure account lockout
- [ ] Set `MILVA_ENV=prod` environment variable

### Infrastructure

- [ ] Place databases on private networks
- [ ] Configure reverse proxy with TLS termination
- [ ] Set up firewall rules
- [ ] Disable RabbitMQ management UI or restrict access
- [ ] Enable Redis protected mode
- [ ] Remove default `guest` user from RabbitMQ

### Monitoring

- [ ] Set up alerts for failed login attempts
- [ ] Monitor worker health anomalies
- [ ] Configure log retention policies
- [ ] Enable database backup monitoring

### Regular Maintenance
 
- [ ] Rotate secrets quarterly
- [ ] Update container images for security patches
- [ ] Review activity logs regularly
- [ ] Audit user permissions
- [ ] Test backup restoration procedures

---

## Incident Response

### Signs of Compromise

| Indicator | Action |
|-----------|--------|
| Multiple failed logins from same IP | Review logs, consider IP blocking |
| Unexpected admin user creation | Disable account, investigate |
| Unusual job execution patterns | Review job logs and payloads |
| Database connection spikes | Check for injection attempts |
| Worker heartbeat anomalies | Investigate worker health |

### Response Steps

1. **Contain** - Isolate affected systems
2. **Identify** - Review logs in Seq/Grafana
3. **Eradicate** - Remove threat, rotate all credentials
4. **Recover** - Restore from known-good backups
5. **Document** - Record incident details and lessons learned

---

## Related Documentation

- [Configuration Reference](./06-configuration.md)
- [Secret References](./30-secret-references.md)
- [Deployment Guide](./07-deployment.md)
- [Monitoring Guide](./10-monitoring.md)
- [Maintenance Guide](./11-maintenance.md)
