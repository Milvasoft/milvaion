---
id: operations-runbook
title: "Operations Runbook"
sidebar_label: "Operations Runbook"
sidebar_position: 133
description: "Run Milvaion in production: sizing, the Day-1 checklist, what to monitor and alert on, a tested backup and restore, incident playbooks and the upgrade procedure."
keywords: [milvaion operations, runbook, backup restore, pg_dump, disaster recovery, incident playbook, monitoring, alerting, upgrade, sizing]
---

# Operations Runbook

This page is for the team that runs a Milvaion installation. It assumes the installation was made with `deploy/compose/all-in-one.yml`, `deploy/compose/standalone.yml` or the [Helm chart](28-kubernetes-helm.md). Commands use the compose file names; replace the service names with your own if you wrote your own compose file.

For bringing Milvaion into an organisation step by step, see the [Adoption Guide](42-adoption-guide.md).

## Day-1: Sizing

Milvaion has three moving parts: the **API** (dashboard, REST API, scheduler and background services), the **workers**, and the **stores** (PostgreSQL always; Redis and RabbitMQ unless you run the PostgreSQL-only mode).

### Reference Numbers

From [Scaling](09-scaling.md), measured on one machine with every component on it:

| Setup | Throughput |
|---|---|
| Redis + RabbitMQ, one API, one HTTP worker at 64 parallel jobs | 316–350 jobs/s |
| PostgreSQL only (worker gateway), same load | 201–202 jobs/s |
| One worker, simple logging job, concurrency 50 | 500 jobs/s |
| One worker, 100 ms API call, concurrency 10 | 100 jobs/s |

A worker's capacity is `MaxParallelJobs / average job duration`. 10 parallel jobs of 2 seconds each is 5 jobs/s, 18,000 per hour. Most installations are limited by how long their jobs take, not by Milvaion.

### Sizes

| | Small | Medium | Large |
|---|---|---|---|
| Executions per day | under 10,000 | 10,000–500,000 | over 500,000 |
| Mode | PostgreSQL only (`standalone.yml`) or all-in-one | Redis + RabbitMQ | Redis + RabbitMQ (or Kafka) |
| API instances | 1 (2 if you need it to survive a node loss) | 2 | 3 or more, autoscaled |
| API resources, each | 250m CPU, 512 MiB (the chart's request) | 500m–1 CPU, 2 GiB | 1–2 CPU, 4 GiB |
| PostgreSQL | 2 vCPU, 4 GiB, 20 GiB SSD | 4 vCPU, 8 GiB, 100 GiB SSD | 8+ vCPU, 16+ GiB, partitioned occurrence tables (see [Maintenance](11-maintenance.md#table-partitioning-advanced)) |
| Redis | not needed, or 1 vCPU, 1 GiB | 1 vCPU, 2 GiB, AOF on | 2 vCPU, 4 GiB, replica |
| RabbitMQ | not needed, or 1 vCPU, 1 GiB | 2 vCPU, 2 GiB | 3-node cluster, quorum queues |
| Workers | 1 instance per worker type | 2 instances per worker type | sized from `MaxParallelJobs` and job duration; autoscaled on queue depth |
| Retention | defaults (30 days) | defaults, archive after 90 days | shorter retention, archive, partitioning |

These sizes are starting points built from the numbers above and the [resource recommendations](07-deployment.md#resource-recommendations); correct them with what you measure in the pilot. The execution counts are what the stores have to absorb, including logs. The database grows with the number of occurrences and the log lines each one writes; on the test stack below, 125 executions with about 10 log lines each took 12 MB including the empty schema. Measure your own growth during the [pilot](42-adoption-guide.md#phase-2-pilot) and size from that.

PostgreSQL connections: each API instance uses a pool of up to `Maximum Pool Size` in its connection string (80 in the compose files). Keep `max_connections` above `API instances × pool size + workers that use the database + 10`.

## Day-1: Production Checklist

| Item | How | Check |
|---|---|---|
| **TLS** | A reverse proxy or ingress terminates TLS in front of the API. The compose files publish the API on `127.0.0.1` only (`MILVAION_BIND`, `MILVAION_PORT`). | `curl -I https://milvaion.example.com/api/v1/healthcheck` answers 200 over HTTPS; plain HTTP redirects. |
| **TLS to the stores** | `SSL Mode=Require` in the PostgreSQL connection string; TLS for Redis and RabbitMQ if they are on another network. | |
| **Secrets** | Every password and key in a secret store, not in `appsettings.json`: `ConnectionStrings__DefaultConnectionString`, `Milvasoft__Identity__Token__SymmetricPublicKey`, `MilvaionConfig__ApiKey__Secret`, `MilvaionConfig__Secrets__Database__EncryptionKey`, `Milvasoft__FileOperations__Json__EncryptionKey`, the Redis and RabbitMQ passwords. The compose files generate them into the `secrets_*` volumes; the Helm chart into its Secret (or use `auth.existingSecret`). | `docker compose config` / `kubectl get configmap` shows no password. |
| **Encryption key copy** | A copy of `MilvaionConfig__Secrets__Database__EncryptionKey` outside the installation, in your password vault. **Without it every secret, SSO provider and notification channel stored in the dashboard is lost.** | Two people know where it is. |
| **Backups** | Nightly `pg_dump` plus continuous WAL archiving, the secrets, a tested restore. See [Backup and Restore](#backup-and-restore). | One restore done before go-live, and then every quarter. |
| **Retention** | Create the [Maintenance Worker](17-maintenance-worker.md) jobs (`OccurrenceRetentionJob`, `FailedOccurrenceCleanupJob`, `ActivityLogCleanupJob`, `NotificationCleanupJob`, `WorkflowRunRetentionJob`, `DatabaseMaintenanceJob`). They are not created for you. | The jobs exist and their last run is green. |
| **Resource limits** | Memory limits on the API and every worker; CPU requests. The chart sets API 250m / 512Mi requests and a 2Gi memory limit, workers 100m / 256Mi and 1Gi. | `kubectl describe pod` or `docker stats` |
| **Several API instances** | Two or more for availability. Install with one, then scale out: the first start migrates the database. Session affinity for the dashboard's live updates (see [Kubernetes](28-kubernetes-helm.md#scaling-the-api)). | Stopping one instance does not stop dispatching. |
| **Health probes** | Startup `/api/v1/healthcheck/startup`, liveness `/api/v1/healthcheck/live`, readiness `/api/v1/healthcheck/ready`. The chart sets them; for compose, point your load balancer at `/api/v1/healthcheck`. | All return 200. |
| **Worker health** | `Worker:HealthCheck:Enabled` writes `/tmp/live` and `/tmp/ready` for exec probes. | |
| **Monitoring and alerts** | See [Monitoring](#monitoring). | A test alert reached the on-call channel. |
| **Break-glass account** | A local administrator (`rootuser` or another local user with `App.SuperAdmin`) whose password is in the vault, for when SSO is down. | Someone signed in with it this quarter. |
| **Version pinning** | Fixed image tags (`MILVAION_VERSION=2.1.0`, or digests), never `latest`. | |
| **Network** | PostgreSQL, Redis and RabbitMQ reachable only from the API and the workers. RabbitMQ management UI not public. | |

The [Security checklist](12-security.md#security-checklist) has the hardening items in more detail.

## Monitoring

### Health Endpoints

All anonymous, under the API's base path:

| Endpoint | Answers | Use |
|---|---|---|
| `GET /api/v1/healthcheck` | `Ok` | Load balancer |
| `GET /api/v1/healthcheck/live` | `{"status":"Healthy","uptime":...}` | Liveness probe, uptime check |
| `GET /api/v1/healthcheck/ready` | Status of each dependency: `PostgreSQL`, and `Redis` and `RabbitMQ` when they are used | Readiness probe; page when it is not `Healthy` for 2 minutes |
| `GET /api/v1/healthcheck/startup` | 200 once startup (migrations included) is done | Startup probe |

With an API key or user that has `SystemAdministration.List`:

| Endpoint | Shows |
|---|---|
| `GET /api/v1/admin/system-health` | Whether the dispatcher is on (`dispatcherEnabled`), active job count, queue statistics |
| `GET /api/v1/admin/queue-stats` | Message count, consumers and health per queue |
| `GET /api/v1/admin/database-statistics` | Database size and table statistics |
| `GET /api/v1/admin/resource-usage` | Memory and CPU of the API process |
| `GET /api/v1/admin/diagnostics/services` | Background services and their memory |
| `GET /api/v1/workers/coverage` | The worker ids that jobs of the current project name, split into `served` and `unserved` (no worker serves them, so their jobs stay queued) |
| `GET /api/v1/jobs/upcoming?withinHours=24` | Next run of every job, and whether the scheduler is reachable |

### Metrics

The API serves Prometheus metrics at `/api/metrics` (`MilvaionConfig:OpenTelemetry:ExportPath`) when `MilvaionConfig:OpenTelemetry:Enabled` is true, which is the default. The names, from the `Milvaion.BackgroundServices` meter, are listed in [Monitoring](10-monitoring.md#available-metrics); the bundled Grafana dashboards in `build/grafana` use them.

:::warning Check that the endpoint returns data
In a test of the 2.1.0 image, `/api/metrics` answered `200` with an empty body. Before you build alerts on these metrics, check that a scrape returns series (`curl -s https://milvaion.example.com/api/metrics | head`). Until it does, alert on the health endpoints, the admin endpoints above and Milvaion's own alerts.
:::

### What to Alert On

| Signal | Source | Suggested threshold | Severity |
|---|---|---|---|
| API not ready | `/api/v1/healthcheck/ready` not 200, or not `Healthy` | 2 minutes | Page |
| All API instances down | `/api/v1/healthcheck/live` from outside | 1 minute | Page |
| Dispatcher stopped | `dispatcherEnabled: false` in `/api/v1/admin/system-health` while nobody is doing maintenance | 5 minutes | Page |
| No worker heartbeats | `sum(rate(milvaion_worker_discovery_heartbeats_total[5m])) == 0` | 2 minutes | Page |
| Dispatch failures | `rate(milvaion_dispatcher_dispatch_failures_total[5m]) > 0` | 5 minutes | High |
| Dead-letter growth | `increase(milvaion_failed_handler_processed_total[10m]) > 50`, or `FailedOccurrenceReceived` alerts | 10 minutes | High |
| Queue backlog | `messageCount` of `scheduled_jobs_queue` (or a worker queue) above `QueueDepthWarningThreshold` (5,000) and growing | 15 minutes | High; Critical at `QueueDepthCriticalThreshold` (10,000) |
| Zombie occurrences | `increase(milvaion_zombie_detector_detected_total[15m]) > 5` | 15 minutes | Medium |
| Background service errors | `rate(milvaion_background_service_errors_total[5m]) > 0` | 10 minutes | Medium |
| PostgreSQL disk | Free space on the data volume | below 20% | High; Page below 10% |
| PostgreSQL connections | `count(pg_stat_activity) / max_connections` | above 80% | High |
| Redis memory | `used_memory / maxmemory` | above 80% | High |
| RabbitMQ | Node down, memory or disk alarm | any | Page |
| Backup | Age of the newest successful backup | over 26 hours | High |

### Milvaion's Own Alerts

Milvaion sends alerts about itself through the channels in **Settings → Notification channels**, routed by **Settings → Alert rules** (see [Alerting](19-alerting.md)). Route at least these to the operations channel:

| Alert | Means |
|---|---|
| `DatabaseConnectionFailed` | The API lost PostgreSQL |
| `RedisConnectionFailed` | The API lost Redis |
| `RabbitMQConnectionFailed` | The API lost RabbitMQ |
| `QueueDepthCritical` | A queue passed the critical threshold |
| `WorkerDisconnected` | A worker stopped sending heartbeats |
| `ServiceDegraded` | A background service entered degraded mode or stopped after repeated failures |
| `MemoryLeakDetected` | A background service keeps growing |
| `JobDispatcherMemoryUsageCritical` | The dispatcher's memory is high |
| `ApiKeyExpiring`, `ApiKeyExpired` | An API key used by CI or a worker needs rotating |
| `UnknownException` | An unhandled error in the API |

Route `JobExecutionFailed`, `JobAutoDisabled`, `ZombieOccurrenceDetected`, `JobMisfired` and `FailedOccurrenceReceived` to the teams that own the jobs, preferably with project channels (see [Projects](41-projects.md)).

A notification channel cannot tell you that the API itself is down: it is the API that sends them. Keep one external check (the health endpoints) on a separate monitoring system.

## Backup and Restore

### What Holds State

| Where | What | Back up? |
|---|---|---|
| **PostgreSQL** (`MilvaionDb`) | Everything that matters: jobs, workflows, executions and logs, users, roles, projects, API key records, the encrypted dashboard secrets, SSO providers, notification channels, audit log, settings. In the PostgreSQL-only mode also the queue, locks and schedule. | **Yes**, nightly dump plus WAL archiving. |
| **The keys** | `MilvaionConfig__Secrets__Database__EncryptionKey` (dashboard secrets, SSO providers, notification channels), `MilvaionConfig__ApiKey__Secret` (every API key), `Milvasoft__Identity__Token__SymmetricPublicKey` (sign-in tokens), `Milvasoft__FileOperations__Json__EncryptionKey`, and the store passwords. In the compose files they are all in the `secrets_master` volume; in Helm in the chart's Secret or your `existingSecret`. | **Yes**, separately from the database dump, encrypted, in your vault. |
| **Redis** | The live schedule (next run of each job), locks, worker registrations, counters, the emergency stop switch. | Not required. On start the API rebuilds the schedule from the database (see below). Keep AOF on so a Redis restart does not lose it. |
| **RabbitMQ** | Messages in flight: dispatched jobs not yet picked up, status updates and logs not yet stored. | No. Queues are durable across restarts; on a full loss, the in-flight jobs show up as zombies and are failed and retried by the zombie detector. |
| **Workers** | With offline resilience on, a local SQLite file of status updates and logs that could not be sent yet (`Worker:OfflineResilience:LocalStoragePath`). | No. Give it a volume so a worker restart during a broker outage does not lose it. |

:::danger Losing the encryption key loses the secrets
Dashboard secrets are encrypted with `MilvaionConfig__Secrets__Database__EncryptionKey`. A database backup without that key restores the secrets as rows nobody can read. There is no recovery: every secret, SSO provider secret and notification channel password has to be entered again. Keep the key in your vault, separate from the backups, and test that you can find it.
:::

### Backing Up PostgreSQL

**Nightly logical dump.** The custom format (`-Fc`) is compressed and can be restored selectively:

```bash
pg_dump -h db.internal -U milvaion -d MilvaionDb -Fc -f /backups/milvaion_$(date +%Y%m%d_%H%M%S).dump
```

With the compose files:

```bash
docker compose -f all-in-one.yml exec -T postgres pg_dump -U postgres -d MilvaionDb -Fc > milvaion.dump
```

`pg_dump` takes a consistent snapshot while the API keeps working; there is no need to stop anything.

**Continuous archiving** for a recovery point of minutes instead of a day: enable WAL archiving on the server (`wal_level = replica`, `archive_mode = on`, `archive_command` to your storage) and take a base backup with `pg_basebackup` or a tool such as pgBackRest, Barman or WAL-G. Managed PostgreSQL services (RDS, Azure Database, Cloud SQL) do this for you with point-in-time restore; turn it on and set the retention. A point-in-time restore of `MilvaionDb` is restored like a dump: stop the API, restore, start the API.

**Large installations.** Executions and their logs are most of the database. [Maintenance](11-maintenance.md#exclude-large-tables-from-daily-backups) shows how to dump them separately or less often.

### Backing Up the Keys

Compose: the `secrets_master` volume holds every generated password and key. Copy it whenever it changes (in practice once, after the first start):

```bash
docker run --rm -v <project>_secrets_master:/from:ro postgres:16-alpine \
  tar czf - -C /from . > secrets_master.tgz
```

Store the file encrypted (for example `gpg -c` or your vault's file storage). Its content is every password of the installation.

Helm: `kubectl get secret -n milvaion <release>-milvaion -o yaml > milvaion-secret.yaml` (or your `existingSecret`), and store it the same way.

If you supply the keys yourself (environment variables from a vault), the vault is the backup.

### Restore Order

1. **Keys first.** Put the keys back exactly as they were: the `secrets_master` volume, the Kubernetes Secret, or the vault entries. With new keys the database still restores, but every API key, every signed-in session and every dashboard secret is invalid.
2. **PostgreSQL.** Start the database alone, empty, and restore into it.
3. **Redis and RabbitMQ.** Start them empty. Nothing to restore.
4. **The API**, one instance. It finds the schema up to date (`Database initialization result: Already initialized!`), rebuilds the schedule in Redis from the jobs (`Startup recovery completed. Schedule: N added`), and starts dispatching. Then scale out.
5. **Workers.** They register again on start.

**Runs missed during the outage.** Redis held the record of the outage, so after a restore it is gone. The API derives it from the database instead: when the schedule store has no record of any dispatcher poll, startup recovery takes the newest execution in the database as the start of the outage and the start of the API as its end, logs `The schedule store had no record of earlier dispatcher polls ...` with that time, and puts each recurring job at its first run after that time. The dispatcher then treats those runs as missed and applies each job's [missed-run policy](31-scheduling.md#missed-runs): `RunOnce` (the default) runs one catch-up, `RunAll` runs up to `maxCatchUpRuns`, `Skip` records one skipped execution. Jobs with no run due in the outage start at their next cron time.

What this cannot know:

- **Runs after the backup.** The start of the outage is the newest execution *in the restored database*. Runs that happened between the backup and the failure are not in it, so they count as missed and are caught up again under `RunOnce` or `RunAll`. With a nightly dump this can be most of a day; with WAL archiving (point-in-time restore) it is minutes. If those jobs must not run twice, start the API first with `MilvaionConfig__JobDispatcher__Enabled=false` (no dispatching, no recovery), switch them off (`milvaion jobs disable --tag ...` or the Jobs page) or set their policy to `Skip`, then restart the API without the setting.
- **A quiet installation.** If nothing ran for a while before the failure, the outage is taken to start at the last execution. That is still correct for the policy: a run due in that time did not happen either.
- **The PostgreSQL-only mode** keeps the record of the outage in PostgreSQL. A restore brings it back with the rest, and the outage is measured from the last poll in the dump.
- **Multiple API instances.** Only the instance that wins the startup recovery lock derives the outage. Start one instance first, as the restore order says.

### Tested Procedure (Compose)

This is the procedure as it was run on a local `all-in-one.yml` stack with Milvaion 2.1.0, compose project `milvaion-runbook`, API on port 5100. Replace `milvaion-runbook` with your project name (the `name:` in the compose file, or your `-p`).

**Before:** 6 jobs (4 run by Milvaion, 2 reported by a Quartz.NET scheduler), 2 dashboard secrets, executions and logs from about 15 minutes of runs. One job, `secret-check`, calls an authenticated API endpoint with an API key that it reads from a dashboard secret (`X-ApiKey: {{secret:runbook-api-key}}`), so it only succeeds if the secret decrypts to the right value. A second job calls the same endpoint without a key and fails (401), to show that the check can fail.

**1. Back up** (the stack keeps running):

```bash
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres \
  pg_dump -U postgres -d MilvaionDb -Fc > milvaion.dump

docker run --rm -v milvaion-runbook_secrets_master:/from:ro postgres:16-alpine \
  tar czf - -C /from . > secrets_master.tgz
```

**2. Check the dump** by restoring it into a scratch database on the same server:

```bash
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres createdb -U postgres restore_check
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres \
  pg_restore -U postgres -d restore_check --no-owner < milvaion.dump
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres psql -U postgres -d restore_check -Atc \
  'select (select count(*) from "ScheduledJobs"), (select count(*) from "JobOccurrences"), (select count(*) from "JobOccurrenceLogs"), (select count(*) from "Secrets")'
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres dropdb -U postgres restore_check
```

Result: `6|125|1201|2` (jobs, executions, log lines, secrets).

**3. Destroy** everything, volumes included:

```bash
docker compose -p milvaion-runbook -f all-in-one.yml down -v
```

**4. Restore:**

```bash
# Containers, network and empty volumes, without starting anything
docker compose -p milvaion-runbook -f all-in-one.yml create

# Keys first: the secrets container keeps existing files and publishes them again
docker run --rm -i -v milvaion-runbook_secrets_master:/to postgres:16-alpine \
  tar xzf - -C /to < secrets_master.tgz

# PostgreSQL alone; wait until it is healthy (the first initialisation can take minutes on a slow disk)
docker compose -p milvaion-runbook -f all-in-one.yml up -d postgres
until docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres pg_isready -U postgres -d MilvaionDb; do sleep 5; done

# The database
docker compose -p milvaion-runbook -f all-in-one.yml exec -T postgres \
  pg_restore -U postgres -d MilvaionDb --no-owner --exit-on-error < milvaion.dump

# Everything else
docker compose -p milvaion-runbook -f all-in-one.yml up -d
until curl -sf http://127.0.0.1:5100/api/v1/healthcheck/ready; do sleep 3; done
```

**5. Verify:**

| Check | Result |
|---|---|
| Row counts in the restored database, before the API started | 6 jobs, 125 executions, 1201 log lines, 2 secrets: the same as the dump |
| API log | `Database initialization result: Already initialized!` and `Startup recovery completed. Schedule: 6 added, 0 already scheduled.` No setup token was printed: the administrator exists. |
| Sign-in | `rootuser` with the old password works; `GET /api/v1/setup/status` answers `false` |
| Old API key | Works (the API key signing secret came back with the volume) |
| Encryption key | `GET /api/v1/secrets/settings` shows the same `currentKeyId` as before the backup |
| Jobs | `milvaion get jobs` lists all 6; `milvaion diff -f jobs/` against the original YAML: `0 to create, 0 to update, ... 4 unchanged` |
| Secrets decrypt | `secret-check` runs `Completed` again from the first run after the restore; the job without a key still fails |
| History | Executions and logs from before the backup are on the job pages |

**Timings** on a Windows 11 PC with Docker Desktop (slow disk sync; a Linux server is faster):

| Step | Time |
|---|---|
| `pg_dump` (12 MB database, 220 KB dump) | 11 s, most of it `docker compose exec` start-up |
| Copy of `secrets_master` | under a minute, all of it container start-up |
| `compose create` | 36 s |
| Keys restore | 22 s |
| PostgreSQL first start until healthy | 2 min 24 s (initialising an empty data directory) |
| `pg_restore` | 1 min 42 s |
| Rest of the stack until `/ready` answers 200 | 1 min 44 s |
| **Total restore** | **6 min 49 s** |

The database size, not the procedure, dominates on a real installation: time a restore of your own dump to know your recovery time.

**What happens without the key.** To check the warning above, the encryption key alone was then replaced with a new one and the API restarted. The dashboard still listed both secrets with their old key id (`45b191a9be860b69`), the settings showed a new `currentKeyId`, and every run of `secret-check` failed before reaching a worker with:

```text
Secret resolution failed, so the job was not published to a worker. Job data references secret(s) could not be read:
runbook-api-key (db: The key that encrypted this secret (id 45b191a9be860b69) is not configured.
Add it to MilvaionConfig:Secrets:Database:PreviousEncryptionKeys.).
```

Putting the original key back from `secrets_master.tgz` and restarting the API made the next run `Completed`.

## Incident Playbooks

Each playbook: what you see, what to check, what to do. Commands assume `curl` with an API key in `$K` (`-H "X-ApiKey: $K"`) that has `SystemAdministration.List`, and the compose service names.

### Stopping Jobs in an Emergency

Two tools, used together:

| | Emergency stop | Bulk disable |
|---|---|---|
| What | No API instance dispatches anything | The chosen jobs are switched off (`isActive: false`) |
| How | **Monitoring → Emergency stop**, or `POST /api/v1/admin/jobdispatcher/stop?reason=...`; `.../resume` to undo | **Jobs** page (table view): select jobs or use **Disable all**; `milvaion jobs disable --all` / `--tag x` / `--worker w` / job names; `PUT /api/v1/jobs/active` |
| Scope | Every job and workflow of the installation | All jobs of the current project, a tag, a worker, or the selected jobs. External jobs are never switched |
| Lasts | Until resumed; kept in Redis, so lost if Redis loses its data | In the database, until the jobs are enabled again or the next `milvaion apply` puts the files' `active` back |
| Afterwards | Runs missed while it was on follow each job's missed-run policy on resume | Enabled jobs resume at their next cron time; nothing is caught up |
| Permission | `SystemAdministration.Update` | `ScheduledJobManagement.BulkSetActive` |

In an incident: emergency stop first (it acts at once on everything), then bulk-disable what must stay off, then resume. Each bulk switch is one entry in the activity log. To undo, `milvaion jobs enable` with the same filter, or `milvaion apply` your job files (which restores each job's own state). The bulk permission is new in this version: existing roles do not have it, so add it to the roles of the people on call.

### Jobs Stuck in Queued

**Symptom.** Executions stay **Queued**; the job page or the Jobs list shows **No worker**.

**Check.**

1. `GET /api/v1/workers/coverage`: is the job's worker in `unserved`? Since 2.0.1, a job whose worker no worker of its project serves is marked **No worker** and stays queued.
2. **Workers** page: is the worker there, **Active**, and does it list the job type?
3. Gateway workers (`Worker:Transport:Type` = `Http`) serve only the project of their API key. A job in another project is never picked up by them.
4. `GET /api/v1/admin/queue-stats`: the worker's queue has messages and `consumerCount` 0?

**Fix.**

- Start the worker, or fix its connection (RabbitMQ credentials, `Worker:Http:*` and the API key).
- For a gateway worker in the wrong project: run one with a key created in the job's project and its own worker id, or move the job ([Projects: Moving](41-projects.md#moving-jobs-and-workflows)).
- Wrong `worker` or `jobName` on the job: correct the job (`milvaion apply`).
- Queued executions older than `ZombieOccurrenceDetector:ZombieTimeoutMinutes` (10) are failed by the zombie detector; the next scheduled run will be picked up once a worker serves the job.

### A Worker Shown Offline

**Symptom.** The worker's card says offline, or `WorkerDisconnected` alerts. With Redis coordination, an instance counts as gone when it has not sent a heartbeat for 2 minutes.

**Check.**

1. Is the process running? `docker compose ps`, `kubectl get pods`. Restarts, OOM kills (`docker inspect --format '{{.State.OOMKilled}}'`, `kubectl describe pod`).
2. Worker log: `Heartbeat failed`, RabbitMQ or Redis connection errors, gateway `401`/`403` (revoked or expired key).
3. Clock skew between the worker and the API host.

**Fix.**

- Restart the worker. With `Worker:OfflineResilience:Enabled`, status updates and logs stored while it was disconnected are sent when it reconnects.
- OOM: raise the memory limit or lower `Worker:MaxParallelJobs`.
- Revoked or expired key: create a new key with `WorkerGateway.Connect` in the same project and redeploy the worker.
- A worker that was retired on purpose: delete it on the Workers page so it stops being reported.

### A Zombie Storm

**Symptom.** Many `ZombieOccurrenceDetected` alerts at once; many executions fail with "Zombie detected".

**Check.**

1. Did a worker (or all of them) crash or restart? The zombie detector fails executions that stayed **Running** or **Queued** too long, which is what is left behind when a worker dies mid-run.
2. Was RabbitMQ or the API down? Executions dispatched during the outage stay queued.
3. Are the jobs simply longer than the timeout? Compare their usual duration with `ZombieOccurrenceDetector:ZombieTimeoutMinutes` (10) and the job's own zombie timeout.

**Fix.**

- Fix the underlying outage first. The storm stops on its own once nothing new is left behind.
- Long-running jobs: set the job's **Zombie Timeout** (`zombieTimeoutMinutes` in YAML) and `executionTimeoutSeconds`.
- To keep alerts readable during a known outage, disable the `ZombieOccurrenceDetected` alert rule temporarily, not the detector.
- Afterwards, re-run what matters from the **Failures** page, and check idempotency of the jobs that ran twice.

### A Growing Queue Backlog

**Symptom.** `QueueDepthCritical` alerts; `messageCount` of a queue rises; executions start later and later; `JobMisfired` alerts.

**Check.**

1. `GET /api/v1/admin/queue-stats`: which queue? `scheduled_jobs_queue` or a worker queue means workers are too slow or too few; `status_updates_queue` or `worker_logs_queue` means the API cannot keep up with writing to PostgreSQL.
2. Worker queue: `consumerCount`, the workers' CPU and memory, and whether the jobs themselves got slower (a slow downstream system).
3. `status_updates` / `worker_logs`: PostgreSQL latency and CPU (see below), API CPU.
4. A job that suddenly runs far more often (a wrong cron, `*` in the seconds field).

**Fix.**

- Add worker instances (`docker compose up -d --scale http-worker=4`, `kubectl scale`), or raise `MaxParallelJobs` if the workers have spare CPU and the downstream can take it.
- Slow downstream: lower the job's concurrency instead, and accept the backlog, or pause the job.
- Status or log queue: add API instances, check PostgreSQL, reduce log volume of chatty jobs.
- Wrong schedule: fix the cron and set the job inactive until the backlog drains.
- To stop the inflow at once: emergency stop (`POST /api/v1/admin/jobdispatcher/stop?reason=backlog`). Then switch off the jobs that cause it, so they stay off after the resume: `milvaion jobs disable --tag <tag>` or `--worker <worker id>`, or select them on the Jobs page and use **Disable** (see [Stopping Jobs in an Emergency](#stopping-jobs-in-an-emergency)). Resume with `POST /api/v1/admin/jobdispatcher/resume`.

### PostgreSQL Full or Slow

**Symptom.** `DatabaseConnectionFailed`; `/ready` reports PostgreSQL unhealthy; the dashboard is slow; status and log queues grow.

**Check.**

1. Disk: `df -h` on the data volume; `GET /api/v1/admin/database-statistics/tables` for the largest tables.
2. Retention: do the Maintenance Worker jobs exist and succeed? Without them, executions and logs are never deleted.
3. Connections: `select count(*), state from pg_stat_activity group by state;` against `max_connections`.
4. Slow queries: `pg_stat_statements`, `GET /api/v1/admin/database-statistics/indexes`, `.../bloat`.

**Fix.**

- Full disk: grow the volume first; that is the safe fix. Then free space: create or run `OccurrenceRetentionJob` and `FailedOccurrenceCleanupJob` with shorter retention, delete in batches as in [Maintenance: Batch Deletion](11-maintenance.md#batch-deletion-large-tables), then `VACUUM`. Take a dump before large deletes.
- Too many connections: lower `Maximum Pool Size` per API instance or raise `max_connections`; check for a worker that opens connections without closing them.
- Slow: add the [recommended indexes](11-maintenance.md#indexing), run `DatabaseMaintenanceJob` (VACUUM, ANALYZE), archive old executions, give PostgreSQL more memory.

### RabbitMQ Down

**Symptom.** `RabbitMQConnectionFailed`; `/ready` reports RabbitMQ unhealthy; workers log `BrokerUnreachableException`; nothing new runs.

**What happens.** The dispatcher cannot publish, so due runs wait. Workers that are running jobs finish them and keep their status updates and logs in local storage (offline resilience) until the broker is back. Applications using the Hangfire or Quartz.NET integration keep running their jobs on time and keep the events of those runs in their outbox until the broker is back (see the note below).

**Check.** `docker compose ps rabbitmq` / the pod; RabbitMQ log for memory or disk alarms (`rabbitmq-diagnostics alarms`); disk space of its volume.

**Fix.**

- Restart it; clear the alarm by freeing disk or memory.
- Once it is back, the API and the workers reconnect on their own. Due runs are dispatched; runs missed while no dispatcher could poll follow each job's missed-run policy (one catch-up run by default).
- If the queues were lost, executions that were in flight are failed by the zombie detector after their timeout; re-run them from the **Failures** page if needed.

:::note External scheduler integration during a broker outage
The Hangfire and Quartz.NET integration never waits for the broker: runs go on at their time, and their events are kept in a buffer and a local outbox file in the application and sent in order when RabbitMQ is back (see [External Scheduler: When RabbitMQ Is Unreachable](18-external-scheduler.md#when-rabbitmq-is-unreachable)). Look for `External scheduler event buffer full: dropped N oldest events` in the application's log after a long outage: it means the buffer or the outbox overflowed and the history has gaps; raise `Worker:ExternalScheduler:BufferCapacity` or `MaxOutboxSize` if that matters.

Applications still on the 11.3.1 integration packages (the 2.1.0 sample images) behave differently: their listener waited for the broker before and after every run. In a test, Quartz ran 7 of about 25 due runs of a 10-second job in four minutes without the broker, and those runs were missing from the history. Upgrade the package, or keep the broker up and remove the integration first (see the [Adoption Guide](42-adoption-guide.md#rollback)).
:::

### Redis Down

**Symptom.** `RedisConnectionFailed`; `/ready` reports Redis unhealthy; **Upcoming Executions** shows a banner that the scheduler is unreachable (`schedulerReachable: false`).

**What happens.** The Redis client fails open: reads return empty instead of erroring. The live schedule is in Redis, so nothing new is dispatched until it is back. Running jobs finish. The emergency stop switch lives in Redis as well.

**Fix.**

- Restart Redis. With AOF on, it comes back with the schedule and nothing else is needed.
- If it came back empty, the API rebuilds the schedule on its next start: restart the API instances one by one and look for `Startup recovery completed. Schedule: N added` in the log. A large `added` count means Redis lost its data. The record of the outage was lost with it, so the API derives it from the newest execution in the database and runs missed in it follow each job's missed-run policy, as after a [restore](#restore-order).
- If the emergency stop was on before the outage, switch it on again.
- `GET /api/v1/admin/redis-circuit-breaker` shows the state of the client's circuit breaker.

### A Bad Deploy

**Symptom.** After an upgrade: the API does not become ready, errors in the log, a broken dashboard, jobs failing that worked before.

**Check.**

1. API log from the start: did migrations run (`Applying migration ...`) and did they succeed (`Database initialization result`)?
2. Release notes of the new version: changed behaviour, new required settings.

**Fix.**

- **Workers only:** roll back the worker image tag (`MILVAION_VERSION`, `workers.<name>.image.tag`). Workers hold no state.
- **API, no migration in the release** (the log shows no `Applying migration` on that start): roll back the image tag, or `helm rollback milvaion <revision>`. The previous version runs on the same database.
- **API, the release migrated the database:** migrations only add tables and columns, but an older API may not understand data the new one wrote, as with the 2.0 workflow definitions (see [Upgrading to 2.0: Rolling Back](40-upgrading-to-v2.md#rolling-back)). The supported way back is: stop every API instance and worker, restore the database from the backup taken just before the upgrade (everything since is lost), deploy the previous images, start the API, then the workers. If you cannot lose the data since the upgrade, fix forward and open an issue.
- That is why the upgrade procedure below takes a backup right before every upgrade.

### A Leaked API Key

**Fix first, then check.**

1. **Revoke** the key: **Settings → API keys → Revoke**, or `POST /api/v1/apikeys/apiKey/revoke`. It stops working at once on every API instance. Revoke, do not delete: the record keeps the audit trail.
2. Create a replacement with the same permissions and deploy it where the old one was used. The old key's **Last Used** time tells you whether anything still tries to use it.
3. **Check what it did:** **Settings → Activity log**, filtered on the key (its actions are recorded as `apikey:<name>`), from the time of the leak. Look for changed jobs (job data pointing somewhere new), new secrets, new keys, triggered runs.
4. Undo changes: `milvaion diff -f` against your job files shows any job that was changed; `milvaion apply` puts them back.
5. If you believe `MilvaionConfig__ApiKey__Secret` itself leaked (anyone with it can mint keys), rotate it and increment `MilvaionConfig:ApiKey:Version`. **Every** key stops working; recreate the ones you need. See [Api Keys: Rotating the Signing Secret](24-api-keys.md#rotating-the-signing-secret).

### A Lost Encryption Key

**Symptom.** After a restore, a migration to a new host or a configuration change, jobs that use `{{secret:...}}` fail before reaching a worker with "The key that encrypted this secret (id ...) is not configured"; SSO providers and notification channels show as unreadable.

**Check.** `GET /api/v1/secrets/settings` shows the `currentKeyId` the API has; the Secrets page shows the key id of each secret. If they differ, the API runs with another key than the one that encrypted them.

**Fix.**

- **Find the old key** (vault, `secrets_master` backup, old Kubernetes Secret, old pipeline variable). Either set it back as `MilvaionConfig__Secrets__Database__EncryptionKey`, or keep the new key and add the old one as `MilvaionConfig__Secrets__Database__PreviousEncryptionKeys__0`. Restart the API. This was tested: putting the key back made the next run succeed.
- **If the key is gone for good:** the encrypted values cannot be recovered. Keep the new key, then enter every secret again on the Secrets page, the client secrets and bind passwords of SSO providers, and the passwords and tokens of notification channels. The job definitions refer to secrets by name, so they work again once the values are re-entered.
- Afterwards: store the key in the vault and add it to the restore test.

### SSO Provider Down

**Symptom.** Users cannot sign in with OIDC or LDAP; the identity provider is unreachable or misconfigured.

**What still works.** Password sign-in of **local** users, including `rootuser`, always works, whatever the state of the providers. Users who are already signed in may keep working until their session expires (for LDAP users, their access token: `Milvasoft:Identity:Token:ExpirationMinute`, 90 minutes by default), but nobody new can sign in through the provider. Jobs, workers and API keys do not depend on SSO.

**Fix.**

1. Sign in with the break-glass local administrator (the password is in the vault).
2. If the provider is misconfigured in Milvaion: **Settings → Single sign-on**, correct it, and use **Test** before enabling it again.
3. If the provider is down: wait, or for an urgent need create a temporary local user with the required role, and delete it afterwards.
4. Afterwards, change the break-glass password and check the activity log for what was done with it.

## Upgrades

### Version Policy

- Milvaion uses semantic versions for the API, the built-in workers and the Helm chart, released together (`2.1.0`). Patch releases fix bugs; minor releases add features and may add database migrations; major releases can change behaviour and require the steps in an upgrade guide (see [Upgrading to 2.0](40-upgrading-to-v2.md)).
- The .NET SDK packages, the CLI and the Terraform provider are versioned on their own. The release notes of each API release name the SDK version that goes with it.
- Every key has a default that keeps the earlier behaviour; renamed or removed keys are listed in the upgrade notes.
- Security fixes go to the latest release. Plan to stay within one minor version of the latest.

### Before Each Upgrade

1. **Read the release notes** on the [GitHub releases](https://github.com/Milvasoft/milvaion/releases) page for every version between yours and the target, and the upgrade guide for a major version. Look for: migrations, changed defaults, new permissions you have to grant to roles, changed behaviour of workflows or alerts.
2. **Upgrade staging first** with a copy of production's database (a restored dump), and let it run for a day with the same jobs (`milvaion apply` the same files).
3. **Back up** the database right before the production upgrade, and check that the dump restores.

### Order

| Step | What | Notes |
|---|---|---|
| 1 | API | Run **one** instance while it migrates: scale down to one, change the image tag, wait for `/api/v1/healthcheck/ready` to answer 200 and for `Database initialization result` in the log, then scale out again. Helm: `helm upgrade` with `api.replicaCount=1` and autoscaling off, then restore them. |
| 2 | Built-in workers | Change their image tags. Older workers keep working against a newer API in the meantime. |
| 3 | Your own workers | Update the SDK packages to the version named in the release notes, rebuild, redeploy. |
| 4 | Hangfire / Quartz.NET applications | Update the integration package with your next deploy of those applications. |
| 5 | CLI and Terraform provider | Use the releases that go with the API. |

Workers go after the API because a newer worker can send fields an older API does not read, while an older worker is understood by a newer API.

### Rolling Back

- Before the API started on the new version, nothing changed: just keep the old tag.
- After it started: if the API log shows no `Applying migration` for that start, the old image runs on the same database. If it applied migrations, the safe way back is restoring the pre-upgrade backup, as described under [A Bad Deploy](#a-bad-deploy). Data written since the upgrade is lost, so decide quickly, or fix forward.
- Workers can always go back to the previous tag.

## Related Documentation

- [Adoption Guide](42-adoption-guide.md): evaluation, shadow mode, pilot and migration
- [Deployment](07-deployment.md) and [Kubernetes (Helm)](28-kubernetes-helm.md)
- [Monitoring](10-monitoring.md) and [Alerting](19-alerting.md)
- [Reliability](08-reliability.md): retries, dead letters, zombies, schedule recovery
- [Maintenance](11-maintenance.md): retention, indexes, vacuum
- [Security](12-security.md) and [Api Keys](24-api-keys.md)
