---
id: configuration
title: Configuration
sidebar_position: 6
description: Complete configuration reference for Milvaion API, workers, and infrastructure.
---

# Configuration Reference

This page documents all configuration options for Milvaion API and Workers.

## Milvaion API Configuration

### appsettings.json Structure

```json
{
  "ConnectionStrings": {
    "DefaultConnectionString": "Host=your_host;Port=5432;Database=MilvaionDb;Username=your_username;Password=your_password;Pooling=true;Minimum Pool Size=20;Maximum Pool Size=100;Connection Lifetime=900;Connection Idle Lifetime=180;Command Timeout=30;Include Error Detail=true"
  },
  "MilvaionConfig": {
    "Logging": {
      "Seq": {
        "Enabled": true,
        "Uri": "http://seq:5341"
      }
    },
    "OpenTelemetry": {
      "Enabled": true,
      "ExportPath": "/api/metrics",
      "Service": "milvaion-backend",
      "Environment": "milvaion-test",
      "Job": "app-metrics",
      "Instance": "milvaion-test",
      "CollectorUrl": "http://grafana-alloy:4317"
    },
    "Redis": {
      "ConnectionString": "redis:6379",
      "Password": "",
      "Database": 0,
      "ConnectTimeout": 5000,
      "SyncTimeout": 5000,
      "KeyPrefix": "Milvaion:JobScheduler:",
      "DefaultLockTtlSeconds": 600
    },
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "guest",
      "Password": "guest",
      "VirtualHost": "/",
      "Durable": true,
      "AutoDelete": false,
      "ConnectionTimeout": 30,
      "Heartbeat": 60,
      "AutomaticRecoveryEnabled": true,
      "NetworkRecoveryInterval": 10,
      "QueueDepthWarningThreshold": 5000,
      "QueueDepthCriticalThreshold": 10000,
      "ManagementEnabled": false,
      "ManagementPort": 15672
    },
    "JobDispatcher": {
      "Enabled": true,
      "PollingIntervalSeconds": 1,
      "BatchSize": 100,
      "LockTtlSeconds": 600,
      "EnableStartupRecovery": true
    },
    "WorkerAutoDiscovery": {
      "Enabled": true
    },
    "ZombieOccurrenceDetector": {
      "Enabled": true,
      "CheckIntervalSeconds": 300,
      "ZombieTimeoutMinutes": 10
    },
    "LogCollector": {
      "Enabled": true,
      "BatchSize": 100,
      "BatchIntervalMs": 1000
    },
    "StatusTracker": {
      "Enabled": true,
      "BatchSize": 50,
      "BatchIntervalMs": 500
    },
    "FailedOccurrenceHandler": {
      "Enabled": true
    },
    "JobAutoDisable": {
      "Enabled": true,
      "ConsecutiveFailureThreshold": 5,
      "FailureWindowMinutes": 60
    }
  }
}
```

### Connection Strings

| Setting | Description |
|---------|-------------|
| `DefaultConnectionString` | PostgreSQL connection string |

### OpenTelemetry

Open telemetry configurations. Set null or empty via environment variables if you don't want export telemetry.

The Prometheus endpoint (`ExportPath`, `/api/metrics`) has no authentication, because Prometheus scrapes without credentials. It answers only callers from `ScrapeAllowedNetworks` that did not come through a reverse proxy (a request with `X-Forwarded-For`, `Forwarded` or `X-Real-IP` gets 404). Everyone else gets 404.

| Setting | Default | Description |
|---------|---------|-------------|
| `ScrapeAllowedNetworks` | `127.0.0.0/8`, `::1/128`, `10.0.0.0/8`, `172.16.0.0/12`, `192.168.0.0/16`, `fc00::/7` | Networks Prometheus may scrape from, in CIDR notation. |

An in-cluster Prometheus (the Helm chart's ServiceMonitor) or one on the same Docker network scrapes the pod or container directly and keeps working. To scrape from elsewhere, list that network: `MilvaionConfig__OpenTelemetry__ScrapeAllowedNetworks__0=203.0.113.0/24`. To allow everyone, as earlier versions did, set `__0=0.0.0.0/0` and `__1=::/0`. Do not route `/api/metrics` through a public ingress.

### CORS and Security Headers

The API and the panel are served from the same origin, so the shipped `Cors:DefaultPolicy` is `SameOrigin`, which allows no other origin. A browser app on another origin needs its own policy:

```json
"Cors": {
  "DefaultPolicy": "Partners",
  "Policies": {
    "Partners": { "Origins": [ "https://portal.example.com" ], "Methods": [ "All" ], "Headers": [ "All" ], "AllowCredentials": false }
  }
}
```

`Cors__DefaultPolicy=AllowAll` restores the earlier behaviour (any origin). `appsettings.Development.json` keeps `AllowAll` for local development.

Every response carries `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Content-Security-Policy: frame-ancestors 'none'` and `Referrer-Policy: no-referrer`, so the panel cannot be framed by another site. To embed the panel in another site, set `MilvaionConfig__SecurityHeaders__Enabled=false` and set the headers you need at your reverse proxy.

### Coordination

API instances share locks, the schedule, dashboard counters and the worker registry through a coordination store.

| Setting | Default | Description |
|---------|---------|-------------|
| `Coordination:Type` | `Redis` | `Redis` or `Postgres`. With `Postgres` this state is kept in the application database (`DefaultConnectionString`), the `MilvaionConfig:Redis` section is not needed and the Redis health check is not registered. Independent of `Transport:Type`. |

With `Postgres`:

- Use a direct or session-pooled connection. Instances notify each other with `LISTEN/NOTIFY`, which a transaction-pooling proxy (PgBouncer in `transaction` mode) does not deliver. Each instance keeps one connection open for it.
- Cached database statistics are kept per instance.
- When the database is unavailable, coordination calls answer with a fallback, as they do for Redis. After 5 failures in a row they pause for 30 seconds before trying again.
- Workers on RabbitMQ or Kafka listen for cancellations on Redis, so cancelling a running job does not reach them. HTTP workers get cancellations through the worker gateway.
- Switching the store does not move existing state. The schedule and the counters are rebuilt from the database at startup; workers appear again when they register, so restart them after the switch.

### Redis Configuration

Used when `Coordination:Type` is `Redis`.


| Setting | Default | Description |
|---------|---------|-------------|
| `ConnectionString` | `localhost:6379` | Redis server address |
| `Password` | `""` | Redis password (if auth enabled) |
| `Database` | `0` | Redis database index (0-15) |
| `ConnectTimeout` | `5000` | Connection timeout in milliseconds |
| `SyncTimeout` | `5000` | Sync timeout for Redis operations in milliseconds. |
| `KeyPrefix` | `Milvaion:JobScheduler:` | Prefix applied to **every** key this application writes: the schedule, job cache, locks, the worker registry and its per-instance counters, and API key entries. Two deployments sharing one Redis instance must use different prefixes, or they will overwrite each other's state. Workers must be given the matching `Worker:Redis:KeyPrefix`. |
| `DefaultLockTtlSeconds` | `600` | Default lock TTL in seconds. |

#### Why the key prefix matters

Redis grants ACLs on **key patterns**, not on database numbers. Selecting a different
`Database` therefore isolates nothing: a user allowed to read `workers:*` reads it in every
database of the instance.

The prefix is what makes isolation expressible. Give each deployment its own, and an ACL rule
scoped to that namespace is enough to keep it separate from every other one sharing the
instance:

```
ACL SETUSER tenant-a on >secret ~Milvaion:TenantA:* +@all
ACL SETUSER tenant-b on >secret ~Milvaion:TenantB:* +@all
```

This only holds if **no key escapes the prefix**. Every key Milvaion writes is built from
`KeyPrefix` — the schedule, the job cache, the locks, the worker registry with its
per-instance counters, and the cached API keys — precisely so that a single pattern covers the
whole footprint. A workload writing outside it would be reachable by every tenant, or by none.

Workers must be configured with the matching `Worker:Redis:KeyPrefix`: the cancellation
channel is derived from it, so a worker on a different prefix subscribes to a channel the API
never publishes to and silently stops honouring cancellations.

### Message Transport

| Setting | Default | Description |
|---------|---------|-------------|
| `Transport:Type` | `RabbitMQ` | `RabbitMQ`, `Kafka` or `Postgres`. With `RabbitMQ` and `Kafka`, every worker must use the same one (`Worker:Transport:Type`). With `Kafka`, the RabbitMQ settings below are ignored and the `MilvaionConfig:Kafka` section applies; see [Using Kafka](34-using-kafka.md) for its settings. |

#### PostgreSQL transport

With `Transport:Type` set to `Postgres`, messages are kept in a queue table of the application database and no broker is needed. The `MilvaionConfig:RabbitMQ` and `MilvaionConfig:Kafka` sections are ignored. Workers never connect to the database: they use the [worker gateway](37-worker-gateway.md). RabbitMQ and Kafka workers cannot receive jobs on this transport.

| Setting | Default | Description |
|---------|---------|-------------|
| `PostgresTransport:LeaseSeconds` | `60` | How long a message stays with a consumer that stops renewing it. The messages of a crashed consumer are delivered again after this time. |
| `PostgresTransport:PollIntervalMs` | `1000` | How often a consumer looks for messages when no notification arrives. |
| `PostgresTransport:MaxDeliveries` | `10` | Deliveries without an answer after which a message is dead-lettered. A requeued message does not count. |
| `PostgresTransport:DeadLetterRetentionDays` | `14` | Days a dead-lettered message is kept in a `.dead` queue. |
| `PostgresTransport:QueueDepthWarningThreshold` | `5000` | Waiting messages at which a queue is reported with a warning. |
| `PostgresTransport:QueueDepthCriticalThreshold` | `10000` | Waiting messages at which a queue is reported as critical. |

Delivery is at least once. Dead job messages go to the failed occurrence queue; other dead messages are kept in `<queue>.dead`. Messages hold `{{secret:name}}` references, not the resolved values. The connection note under [Coordination](#coordination) applies here too.

### RabbitMQ Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Host` | `localhost` | RabbitMQ server hostname |
| `Port` | `5672` | AMQP port |
| `Username` | `guest` | RabbitMQ username |
| `Password` | `guest` | RabbitMQ password |
| `VirtualHost` | `/` | Virtual host name |
| `Durable` | `true` | Whether the queue should be durable (survives broker restart). |
| `AutoDelete` | `false` | Whether the queue should auto-delete when no consumers. |
| `QueueType` | `Classic` | RabbitMQ queue type used when declaring queues. Accepted values: `Classic`, `Quorum`. Must match the value used by any connected worker's `Worker:RabbitMQ:QueueType` setting for the same queues, otherwise RabbitMQ rejects the redeclare with a `PRECONDITION_FAILED` error. Changing this value for an already-existing queue requires deleting the queue in RabbitMQ first, since RabbitMQ does not support converting a queue's type in place. |
| `PublisherConfirms` | `true` | Whether publishing channels wait for the broker to acknowledge each message. With confirms on, a publish only completes once RabbitMQ has accepted the message and throws on nack or timeout; with them off it returns as soon as the bytes leave the socket, so a dropped message goes unreported. Turning it off saves one round trip per publish and is only reasonable where losing a message is acceptable. Consume-only channels never use confirms either way. |
| `ConnectionTimeout` | `30` | Connection timeout in seconds. |
| `Heartbeat` | `60` | Heartbeat interval in seconds (0 = disabled). |
| `AutomaticRecoveryEnabled` | `true` | Automatic connection recovery enabled. |
| `NetworkRecoveryInterval` | `10` | Network recovery interval in seconds. |
| `QueueDepthWarningThreshold` | `5000` | Message count that triggers a Warning health status. |
| `QueueDepthCriticalThreshold` | `10000` | Message count that triggers a Critical health status. |
| `ManagementEnabled` | `false` | Enable RabbitMQ Management HTTP API integration for richer queue stats and dynamic queue discovery. |
| `ManagementPort` | `15672` | RabbitMQ Management plugin HTTP port. Used when `ManagementEnabled` is `true`. |

### Job Dispatcher Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable/disable job dispatching |
| `PollingIntervalSeconds` | `10` | How often to check for due jobs. The shipped `appsettings.json` sets `1`. Every run can start up to this late, and a job scheduled more often than this runs at most once per poll, so keep it at 1-5 seconds. |
| `BatchSize` | `100` | Max jobs to dispatch per poll |
| `LockTtlSeconds` | `600` | Distributed lock TTL (10 min) |
| `EnableStartupRecovery` | `true` | Whether to perform zombie job recovery on startup. Default: true. |

### Worker Auto Discovery Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable worker auto discovery |

### Zombie Detector Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable zombie job detection |
| `CheckIntervalSeconds` | `300` | Interval (in seconds) between zombie detection checks. Default: 300 seconds (5 minutes). |
| `ZombieTimeoutMinutes` | `10` | Timeout (in minutes) before marking a Queued occurrence as zombie. Default: 10 minutes |

### Log Collector Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable log collection. |
| `BatchSize` | `100` | Batch size for processing log entries. |
| `BatchIntervalMs` | `1000` | Interval in milliseconds between processing batches. |

### Status Tracker Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable status tracking |
| `BatchSize` | `50` | Batch size for processing status updates. |
| `BatchIntervalMs` | `500` | Interval in milliseconds between processing batches. |


### Failed Occurrence Handler Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable failed occurrence handling |

### Job Auto Disable Configuration

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable auto-disable jobs on consecutive failures |
| `ConsecutiveFailureThreshold` | `5` | Number of consecutive failures before a job is automatically disabled. Individual jobs can override this with their own AutoDisableThreshold setting. Default: 5 consecutive failures |
| `FailureWindowMinutes` | `60` | Time window in minutes for counting consecutive failures. Failures older than this window don't count towards the threshold. This prevents jobs from being disabled due to old historical failures. Default: 60 minutes (1 hour) |

### Notifike Delivery Configuration

Milvaion can hand its e-mail alerts and internal notifications to Notifike, the company's notification service, over Notifike's HTTP integration API. It sits under `MilvaionConfig:Notifike`, is **off by default**, and is read at startup. While it is off, or if the base URL or API key is missing or invalid, the local paths work as before.

```json
{
  "MilvaionConfig": {
    "Notifike": {
      "Enabled": false,
      "SendOnlyInProduction": true,
      "BaseUrl": "https://api.notifike.example.com",
      "ApiKey": "YOUR_NOTIFIKE_API_KEY",
      "UseForEmail": true,
      "UseForInternalNotifications": true
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `false` | Turns Notifike delivery on. |
| `SendOnlyInProduction` | `true` | Uses Notifike only in the production environment; elsewhere the local paths apply. |
| `BaseUrl` | empty | Base address of the Notifike API. |
| `ApiKey` | empty | Key of the Notifike application, sent in the `X-Api-Key` header. Keep it out of source control, for example with `MilvaionConfig__Notifike__ApiKey`. It is never logged or shown in the configuration screens. |
| `UseForEmail` | `true` | Sends e-mail alerts through Notifike (`POST /api/v1.0/notifications/send`) instead of SMTP. |
| `UseForInternalNotifications` | `true` | Also puts internal notifications in the recipients' Notifike in-app boxes (`POST /api/v1.0/inApp/send`), with the user name as `UserKey`. |

What changes when it is on:

- **E-mail alerts** go to the `Alerting:Channels:Email:DefaultRecipients` list without using the SMTP settings. The Email channel must still be enabled. A Notifike failure is reported as a failed channel; Milvaion does not fall back to SMTP.
- **Internal notifications** are still stored locally, because Milvaion's own notification screens read those rows. The Notifike box receives a copy, and a Notifike failure does not affect the local notification.
- **The Email Worker** is not affected. Its jobs choose an SMTP configuration and can set From, Cc, Bcc, Reply-To, custom headers, receipts and inline images, which Notifike has no equivalent for.

### Crewhall Alert Channel Configuration

Crewhall is an optional alert channel that posts alerts to a Crewhall chat through an incoming webhook. It sits under `MilvaionConfig:Alerting:Channels:Crewhall`, next to the other channels described in the [Alerting guide](./19-alerting.md), and is **off by default**. An enabled channel without a valid webhook URL for its default chat skips the alert.

```json
{
  "MilvaionConfig": {
    "Alerting": {
      "Channels": {
        "Crewhall": {
          "Enabled": false,
          "SendOnlyInProduction": true,
          "DefaultChat": "alerts",
          "Chats": [
            {
              "Chat": "alerts",
              "WebhookUrl": "https://crewhall.example.com/api/hooks/<id>?key=<key>"
            }
          ]
        }
      }
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `false` | Enables the channel. |
| `SendOnlyInProduction` | global `SendOnlyInProduction` | Sends only in the production environment. When unset, the global alerting setting applies. |
| `DefaultChat` | `alerts` | Name of the entry in `Chats` that receives alerts. Shown in the configuration screens. |
| `Chats[].Chat` | - | Name of the chat entry. |
| `Chats[].WebhookUrl` | - | Incoming webhook URL from the chat's webhook settings in Crewhall. The key is part of the URL, so treat it as a secret, for example with `MilvaionConfig__Alerting__Channels__Crewhall__Chats__0__WebhookUrl`. It is never logged or shown in the configuration screens. |

Alerts are posted as cards. Crewhall accepts 60 requests a minute per webhook; requests over that limit are reported as a failed channel and are not retried. The "View Details" button needs an absolute link, so set `Alerting:MilvaionAppUrl` to get it.

Fresh installations route alerts to `Crewhall` from the `Routes` lists in appsettings. On an existing installation the routing already lives in the database, so select `Crewhall` per alert on the Settings screen.

### BasePath Configuration

Milvaion API supports hosting under a configurable sub-path (e.g. `/milvaion`) so that both the UI and the backend API can be scoped to a URL prefix. This is useful when deploying behind a reverse proxy alongside other services.

| Setting | Default | Description |
|---------|---------|-------------|
| `BasePath` | `""` | URL prefix **this application receives requests on**, applied as the ASP.NET path base. Leave empty to host at the root. Example: `/milvaion` |
| `PublicBasePath` | `""` | URL prefix **the browser addresses the application on**, when it differs from `BasePath`. Empty means "same as `BasePath`", which is correct unless a reverse proxy strips the prefix before forwarding. |

When `BasePath` is set:

- The REST API is available at `{BasePath}/api/v1/...` (e.g. `/milvaion/api/v1/jobs`)
- The SignalR hub is available at `{BasePath}/hubs/jobs`
- The Prometheus metrics endpoint is available at `{BasePath}` plus `MilvaionConfig:OpenTelemetry:ExportPath` (`/api/metrics` in the shipped settings)
- The Scalar/OpenAPI documentation is available at `{BasePath}/api/documentation`, when `MilvaionConfig:Developer:ApiDocsEnabled` is `true`
- The SPA (UI) is served at `{BasePath}` and all sub-routes fall back to the SPA index

When `BasePath` is empty or not set, the application is hosted at the root (`/`).

#### No rebuild required

The base path is applied at **startup**, not when the frontend is built. The published image
ships with a placeholder in place of the prefix, and the API substitutes the configured value
into the SPA's assets — the URLs in `index.html`, the loader for lazily routed chunks, and the
PWA manifest scope — as it boots.

One image therefore serves any prefix. Changing the base path means restarting the container,
never rebuilding it.

> `VITE_BASE_PATH` is **not** a runtime setting. It only affects a local `npm run build`, and
> the published image is built with the placeholder regardless. Setting it as a container
> environment variable has no effect; if its value disagrees with the configured base path, the
> API logs a warning at startup saying which value actually applies.

#### Behind a prefix-stripping reverse proxy

Some proxies remove the prefix before forwarding, so the browser asks for `/milvaion/jobs`
while the application receives `/jobs`. The two values then differ:

```yaml
environment:
  - MilvaionConfig__BasePath=              # what this application receives: the root
  - MilvaionConfig__PublicBasePath=/milvaion   # what the browser uses
```

`PublicBasePath` drives everything the browser resolves — asset URLs, the router basename, and
the base URL for API and SignalR calls — while `BasePath` stays the prefix the application is
actually mounted on.

Keeping the prefix end to end is simpler: configure the proxy to pass it through, set only
`BasePath`, and leave `PublicBasePath` empty.

#### Example Configuration

```json
{
  "MilvaionConfig": {
    "BasePath": "/milvaion"
  }
}
```

#### Environment Variable Override

```bash
MilvaionConfig__BasePath=/milvaion
```

#### Docker / docker-compose

```yaml
services:
  milvaion-api:
    image: milvasoft/milvaion-api:latest   # pull from Docker Hub, no rebuild needed
    environment:
      - MilvaionConfig__BasePath=/milvaion
```

To revert to root hosting, remove the override or set it to empty:

```yaml
environment:
  - MilvaionConfig__BasePath=
```

---

### Authentication Configuration (SSO)

Milvaion can federate login to an external identity provider in addition to local username/password. Both providers live under `MilvaionConfig:Authentication` and are **off by default**; values are read at startup, so changing them requires a restart. See the [Security guide](./12-security.md) for the full setup and the identity-ownership model.

```json
{
  "MilvaionConfig": {
    "Authentication": {
      "InactiveUserRetentionDays": 90,
      "Oidc": {
        "Enabled": false,
        "Authority": "https://keycloak.example.com/realms/milvaion",
        "ClientId": "milvaion-spa",
        "RequireHttpsMetadata": true
      },
      "Ldap": {
        "Enabled": false,
        "Host": "ldap.example.com",
        "Port": 636,
        "UseSsl": true,
        "BaseDn": "dc=corp,dc=example,dc=com"
      }
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Authentication:Oidc:Enabled` | `false` | Enables OpenID Connect (browser redirect SSO, e.g. Keycloak). |
| `Authentication:Ldap:Enabled` | `false` | Enables LDAP/Active Directory login via the normal username/password form. |
| `Authentication:InactiveUserRetentionDays` | `90` | Prunes external users who have not signed in for this many days. `0` disables pruning; local users are never touched. |

> Providers can also be managed in the panel, without a restart. A panel provider named `Oidc` or `Ldap` replaces the one configured here. See the [Security guide](./12-security.md#managing-providers-in-the-panel).

> Identity (name, email, group membership) is owned by the provider; the **permission set** of each mirrored role is assigned inside Milvaion. Full field reference for OIDC and LDAP is in the [Security guide](./12-security.md#external-identity-providers-sso).

### Projects Configuration

Projects let several teams share one installation, each with its own jobs, workflows, executions, secrets and API keys. See [Projects](41-projects.md) for members, roles, archiving and moving work between projects.

Projects are switched on and off at runtime by a super admin, in **Settings → Projects**. The configuration key below is optional; when it is set it wins over that switch, which then shows it read-only.

```json
{
  "MilvaionConfig": {
    "Projects": {
      "Enabled": true,
      "RequireExplicitProject": false,
      "CacheSeconds": 30
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `Projects:Enabled` | not set | Not set: the switch in Settings decides (off until turned on). `true` or `false`: wins over the switch. While projects are off every request runs in the Default project and permissions work as before projects. While they are on the API reads the project of each request from the `X-Milvaion-Project` header (or the project of the api key) and applies permissions per project. |
| `Projects:RequireExplicitProject` | `false` | When `true` and projects are on, users must name the project in every request. When `false`, a request without the header runs in the Default project. |
| `Projects:CacheSeconds` | `30` | How long project and membership lookups are cached in memory by each API instance. |

---

## Worker Configuration

### Worker appsettings.json Structure

```json
{
  "Logging": {
    "LogLevel": {
      "Default": "Debug",
      "Microsoft": "Debug",
      "System": "Debug"
    }
  },
  "Worker": {
    "WorkerId": "sample-worker-01",
    "MaxParallelJobs": 128,
    "ExecutionTimeoutSeconds": 300,
    "RabbitMQ": {
      "Host": "rabbitmq",
      "Port": 5672,
      "Username": "guest",
      "Password": "guest",
      "VirtualHost": "/"
    },
    "Redis": {
      "ConnectionString": "redis:6379",
      "Password": "",
      "Database": 0,
      "CancellationChannel": "Milvaion:JobScheduler:cancellation_channel"
    },
    "Heartbeat": {
      "Enabled": true,
      "IntervalSeconds": 5
    },
    "OfflineResilience": {
      "Enabled": true,
      "LocalStoragePath": "./worker_data",
      "SyncIntervalSeconds": 30,
      "MaxSyncRetries": 3,
      "CleanupIntervalHours": 1,
      "RecordRetentionDays": 1
    }
  },
  "JobConsumers": {
    "SimpleJob": {
      "ConsumerId": "simple-consumer",
      "MaxParallelJobs": 32,
      "ExecutionTimeoutSeconds": 120,
      "MaxRetries": 3,
      "BaseRetryDelaySeconds": 5,
      "LogUserFriendlyLogsViaLogger": true
    },
    "SendEmailJob": {
      "ConsumerId": "email-consumer",
      "MaxParallelJobs": 16,
      "ExecutionTimeoutSeconds": 600,
      "MaxRetries": 3,
      "BaseRetryDelaySeconds": 5,
      "LogUserFriendlyLogsViaLogger": true
    }
  }
}
```

### Worker Core Settings

| Setting | Default | Required | Description |
|---------|---------|----------|-------------|
| `WorkerId` | machine name | Yes | Unique identifier for this worker (app-level, user-defined). Example: "test-worker", "email-worker". Same across all replicas/instances. |
| `MaxParallelJobs` | processor count x 2 | No | Maximum parallel jobs this instance can run simultaneously. Default: ProcessorCount * 2 (e.g., 8 cores = 16 parallel jobs). |
| `ExecutionTimeoutSeconds` | `3600` | No | Default maximum execution time allowed for jobs (in seconds). If a job exceeds this timeout, it will be cancelled and marked as TimedOut. Default: 3600 seconds (1 hour). Set to 0 or negative value for no timeout (not recommended). Can be overridden per job consumer in JobConsumerOptions. |

### Worker RabbitMQ Settings

| Setting | Default | Description |
|---------|---------|-------------|
| `Host` | `localhost` | RabbitMQ server |
| `Port` | `5672` | AMQP port |
| `Username` | `guest` | Username |
| `Password` | `guest` | Password |
| `VirtualHost` | `/` | Virtual host |
| `RoutingKeyPattern` | `#` | Queue binding pattern. Don't recommended setting up routing patterns. The scheduler and worker will determine this automatically at runtime. |
| `QueueType` | `Classic` | RabbitMQ queue type used when declaring queues. Accepted values: `Classic`, `Quorum`. Must match the API's `MilvaionConfig:RabbitMQ:QueueType` setting for shared queues, otherwise RabbitMQ rejects the redeclare with a `PRECONDITION_FAILED` error. |
| `PublisherConfirms` | `true` | Whether the worker's publishing channels — status updates, logs, registration, heartbeat, retry and dead-letter republishes — wait for the broker's acknowledgement. Independent of the API's setting: unlike `QueueType`, this is a per-channel client concern and the two sides do not have to agree. |


### Worker Redis Settings

| Setting | Default | Description |
|---------|---------|-------------|
| `ConnectionString` | `localhost:6379` | Redis server |
| `Password` | `""` | Redis password |
| `Database` | `0` | Redis database index |
| `KeyPrefix` | `Milvaion:JobScheduler:` | Prefix used to build the cancellation pub/sub channel name (`{KeyPrefix}cancellation_channel`). Must match the API's `MilvaionConfig:Redis:KeyPrefix` setting so cancellation signals reach the worker. |
| `CancellationChannel` | `{KeyPrefix}cancellation_channel` | Redis pub/sub cancellation channel. Optional explicit override; if not set, it's derived from `KeyPrefix`. If you set this explicitly, you must set the matching value in the scheduler config too. |

### Heartbeat Settings

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Send heartbeats to Redis |
| `IntervalSeconds` | `30` | Heartbeat frequency |
| `JobHeartbeatIntervalSeconds` | `60` | How often a running job's heartbeat is sent |

### Offline Resilience Settings

| Setting | Default | Description |
|---------|---------|-------------|
| `Enabled` | `true` | Enable local SQLite fallback |
| `LocalStoragePath` | `./worker_data` | SQLite database location |
| `SyncIntervalSeconds` | `30` | Interval (in seconds) for syncing pending items to scheduler. Default: 30 seconds |
| `MaxSyncRetries` | `3` | Maximum number of retry attempts for failed sync operations. After max retries, items are marked as synced to prevent blocking. Default: 3 |
| `CleanupIntervalHours` | `1` | Interval (in hours) for cleaning up old synced records. Default: 1 hours |
| `RecordRetentionDays` | `1` | Retention period (in days) for synced records before cleanup. Default: 1 days |

### Job Consumer Settings

Each job type can have its own configuration:

```json
{
  "JobConsumers": {
    "SendEmailJob": {
      "MaxRetries": 5,
      "BaseRetryDelaySeconds": 10,
      "ExecutionTimeoutSeconds": 120
    },
    "GenerateReportJob": {
      "MaxRetries": 2,
      "BaseRetryDelaySeconds": 30,
      "ExecutionTimeoutSeconds": 3600
    }
  }
}
```

| Setting | Default | Description |
|---------|---------|-------------|
| `ConsumerId` | `null` | Consumer identifier (user-defined, e.g., "test-consumer"). Used to identify this specific job consumer. |
| `RoutingPattern` | `null` | Routing patterns this consumer handles. Don't recommended setting up routing patterns. The scheduler and worker will determine this automatically at runtime |
| `MaxParallelJobs` | `10` | Maximum parallel jobs this consumer can run simultaneously. RabbitMQ prefetch count. |
| `ExecutionTimeoutSeconds` | `3600` | Maximum execution time allowed for jobs in this consumer. If a job exceeds this timeout, it will be cancelled and marked as TimedOut. Default: 1 hour (3600 seconds). Set to 0 or negative value for no timeout (not recommended). |
| `MaxRetries` | `3` | Maximum number of retry attempts before moving to DLQ. Default: 3 retries. Set to 0 to disable retries (immediate DLQ on failure). |
| `BaseRetryDelaySeconds` | `5` | Base delay in seconds for exponential backoff retry strategy. Actual delay = BaseRetryDelaySeconds * (2 ^ retryAttempt). Example: BaseRetryDelaySeconds=5 → 5s, 10s, 20s, 40s... Default: 5 seconds. |
| `LogUserFriendlyLogsViaLogger`| `false`  | Determine whether user-friendly logs should be logged via configured IMilvaLogger(ILogger). |


---

## Environment Variables

Both API and Workers support environment variable overrides using double-underscore notation:

### API Environment Variables

```bash
# Connection string
ConnectionStrings__DefaultConnectionString=Host=db.prod.local;...

# Redis
MilvaionConfig__Redis__ConnectionString=redis.prod.local:6379
MilvaionConfig__Redis__Password=secretpassword

# RabbitMQ
MilvaionConfig__RabbitMQ__Host=rabbitmq.prod.local
MilvaionConfig__RabbitMQ__Username=milvaion
MilvaionConfig__RabbitMQ__Password=secretpassword

# Dispatcher
MilvaionConfig__JobDispatcher__PollingIntervalSeconds=2
```

### Worker Environment Variables

```bash
# Core
Worker__WorkerId=worker-prod-01
Worker__MaxParallelJobs=20

# RabbitMQ
Worker__RabbitMQ__Host=rabbitmq.prod.local
Worker__RabbitMQ__Username=worker
Worker__RabbitMQ__Password=secretpassword

# Redis
Worker__Redis__ConnectionString=redis.prod.local:6379

# Job-specific
JobConsumers__SendEmailJob__MaxRetries=5
JobConsumers__SendEmailJob__ExecutionTimeoutSeconds=120
```

### Docker Compose Example

```yaml
services:
  milvaion-api:
    image: milvasoft/milvaion-api:latest
    environment:
      - ConnectionStrings__DefaultConnectionString=Host=postgres;...
      - MilvaionConfig__Redis__ConnectionString=redis:6379
      - MilvaionConfig__RabbitMQ__Host=rabbitmq

  email-worker:
    image: my-company/email-worker:latest
    environment:
      - Worker__WorkerId=email-worker-01
      - Worker__RabbitMQ__Host=rabbitmq
      - Worker__Redis__ConnectionString=redis:6379
      - Worker__MaxParallelJobs=50
```

### Kubernetes ConfigMap/Secret Example

```yaml
apiVersion: v1
kind: ConfigMap
metadata:
  name: worker-config
data:
  Worker__WorkerId: "email-worker"
  Worker__MaxParallelJobs: "20"
  Worker__RabbitMQ__Host: "rabbitmq.default.svc"

---
apiVersion: v1
kind: Secret
metadata:
  name: worker-secrets
stringData:
  Worker__RabbitMQ__Password: "secretpassword"
  Worker__Redis__ConnectionString: "redis.default.svc:6379,password=secret"
```

---

## Common Configuration Patterns

### High-Throughput Email Worker

```json
{
  "Worker": {
    "WorkerId": "email-worker",
    "MaxParallelJobs": 100
  },
  "JobConsumers": {
    "SendEmailJob": {
      "ConsumerId": "email-consumer",
      "MaxParallelJobs": 50,
      "ExecutionTimeoutSeconds": 30,
      "MaxRetries": 5,
      "BaseRetryDelaySeconds": 10,
      "LogUserFriendlyLogsViaLogger": true
    }
  }
}
```

### CPU-Intensive Report Worker

```json
{
  "Worker": {
    "WorkerId": "report-worker",
    "MaxParallelJobs": 4
  },
  "JobConsumers": {
    "GenerateReportJob": {
      "ConsumerId": "report-consumer",
      "MaxParallelJobs": 2,
      "ExecutionTimeoutSeconds": 7200,
      "MaxRetries": 2,
      "BaseRetryDelaySeconds": 60,
      "LogUserFriendlyLogsViaLogger": true
    }
  }
}
```

### Long-Running Data Migration Worker

```json
{
  "Worker": {
    "WorkerId": "migration-worker",
    "MaxParallelJobs": 1,
    "ExecutionTimeoutSeconds": 86400
  },
  "JobConsumers": {
    "DataMigrationJob": {
      "ConsumerId": "migration-consumer",
      "MaxParallelJobs": 1,
      "ExecutionTimeoutSeconds": 86400,
      "MaxRetries": 1,
      "BaseRetryDelaySeconds": 300,
      "LogUserFriendlyLogsViaLogger": false
    }
  }
}
```

---

## What's Next?

- **[Deployment](07-deployment.md)** - Production deployment guide
- **[Reliability](08-reliability.md)** - Retry, DLQ, and error handling
- **[Scaling](09-scaling.md)** - Horizontal scaling strategies
