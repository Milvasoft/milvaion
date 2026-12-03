---
id: adoption-guide
title: "Adoption Guide"
sidebar_label: "Adoption Guide"
sidebar_position: 132
description: "Bring Milvaion into your organisation with low risk: evaluation checklist, shadow mode next to Hangfire, Quartz.NET or cron, a pilot, gradual migration, and a tested rollback at every phase."
keywords: [milvaion adoption, scheduler migration, hangfire migration, quartz migration, cron migration, shadow mode, pilot, rollback, raci]
---

# Adoption Guide

This guide is for a team that runs scheduled jobs today (Hangfire, Quartz.NET, cron, or something home-grown) and wants to move to Milvaion without betting production on it. It is split into four phases. Each phase has an exit criterion and a rollback that was tested on a local stack; you can stop after any phase and keep what you have.

The day-to-day running of an installation (sizing, monitoring, backups, incidents, upgrades) is in the [Operations Runbook](43-operations-runbook.md).

## Summary for Managers

| | Phase 0: Evaluate | Phase 1: Shadow | Phase 2: Pilot | Phase 3: Migrate |
|---|---|---|---|---|
| **What happens** | Security, legal and ops review this page and a test install | Milvaion watches your existing scheduler. It runs nothing | Milvaion runs 1–3 non-critical jobs. The old scheduler keeps their definitions, switched off | Teams move their jobs in batches, as code, each team in its own project |
| **Duration** | 1–2 weeks | 2–4 weeks | 4–6 weeks | per team, 2–8 weeks |
| **Risk to production** | None | Very low: your scheduler keeps executing every job, on time, also while Milvaion or its RabbitMQ is down | Low: only the pilot jobs, each with a switch back | Bounded by batch size |
| **Rollback** | Uninstall | Remove the listener from the application, then stop Milvaion | Switch the job on in the old scheduler, off in Milvaion | Same as the pilot, per batch |
| **Exit criterion** | No blocking finding | Every job visible, alerts trusted, no effect on the old scheduler | Success criteria below met for the whole pilot | The old scheduler has no active jobs left |

**Cost.** Milvaion is free to install and run for your own organisation's use, including every feature. The cost is infrastructure (PostgreSQL, optionally Redis and RabbitMQ, one or more API instances and workers) and the time of the people in the [RACI table](#who-does-what-raci).

**What you can always fall back to.** Your existing scheduler stays installed, configured and able to run every job until Phase 3 is finished. Job definitions in Milvaion can be exported to YAML at any time. The source of every Milvaion release is public.

## Phase 0: Evaluation

The questions below are the ones security, legal and operations teams usually ask. Each answer says what exists today and links to the details. Where something does not exist yet, it says so.

### Security

| Question | Answer |
|---|---|
| Single sign-on? | Yes. **OIDC** (Keycloak, Entra ID, Auth0 and others) and **LDAP / Active Directory**, configured in **Settings → Single sign-on** or in `MilvaionConfig:Authentication`. Both are off by default. Identity stays with your provider; groups map to Milvaion roles. See [Security: External Identity Providers](12-security.md#external-identity-providers-sso). |
| What if the identity provider is down? | Password login for local users, including `rootuser`, always works, whatever state the providers are in. Keep one local administrator as a break-glass account (see the [runbook](43-operations-runbook.md#sso-provider-down)). |
| Role-based access? | Yes. Permissions are grouped per area (`ScheduledJobManagement.*`, `WorkflowManagement.*`, `SecretManagement.*`, ...) and given through roles. See [Enterprise Features](20-enterprise-features.md#permission-management). |
| Can teams be separated? | Yes, with [Projects](41-projects.md): each project has its own jobs, workflows, history, secrets, notification channels and API keys, with Owner, Editor and Viewer roles. Projects separate teams of one organisation; for parties that must not trust each other, run separate installations. |
| Audit log? | Create, update and delete operations by users and API keys are written to the activity log (**Settings → Activity log**, `PATCH /api/v1/activitylogs`). Entities also carry created/updated by and at. The log lives in the application database and is pruned after `MaintenanceConfig:ActivityLogRetention:RetentionDays` (default 60). There is no built-in forwarder to a SIEM; export it through the API or the database if you need longer retention. See [Enterprise Features: Activity Tracking](20-enterprise-features.md#activity-tracking). |
| How are secrets stored? | Secrets entered in the dashboard are encrypted with AES-256-GCM using `MilvaionConfig:Secrets:Database:EncryptionKey`, bound to their project and name, and are write-only: no screen or API returns them. Jobs refer to them as `{{secret:name}}`. HashiCorp Vault, Azure Key Vault, environment variables and configuration are also supported. See [Secret References](30-secret-references.md). |
| API access for CI and scripts? | Scoped [API keys](24-api-keys.md) with an expiry, revocable at once on every instance, with a last-used time. A key cannot be given `App.SuperAdmin`. |
| Default passwords? | None. The compose files generate every password and key on first start; the first administrator is created with a one-time setup token printed to the API log. See [Deployment: First-Run Setup](07-deployment.md#first-run-setup). |
| Network exposure? | The compose files publish only the API, on `127.0.0.1`. Put a TLS reverse proxy in front. PostgreSQL, Redis and RabbitMQ need no inbound access from outside the installation. |
| Container hardening? | The Helm chart runs the API as a non-root user with a read-only root filesystem and no service account token. See [Kubernetes (Helm)](28-kubernetes-helm.md#what-gets-installed). |
| Signed images? | **No.** Images on Docker Hub (`milvasoft/milvaion-*`) are not signed with cosign or Notary. Pin images by digest if you need to be sure what you run. |
| SBOM and provenance? | **Yes, as BuildKit attestations.** Every image build sets `sbom: true` and `provenance: mode=max`, so each published multi-arch image carries an SPDX SBOM and a SLSA provenance attestation per platform. Read them with `docker buildx imagetools inspect milvasoft/milvaion-api:2.1.0 --format '{{ json .SBOM }}'`. They are attached to the image, not signed and not published as separate release files. |
| Other release artefacts? | The CLI release has a SHA-256 checksums file (not signed). The Terraform provider is signed with GPG, as the Terraform Registry requires. The npm SDK is published with npm provenance, the Java SDK is GPG-signed for Maven Central. |
| Vulnerability reporting? | By e-mail to info@milvasoft.com, as described in [`SECURITY.md`](https://github.com/Milvasoft/milvaion/blob/master/SECURITY.md). |

Ask your security team to read [Security](12-security.md) in full; it has a pre-production checklist.

### License

Milvaion 2.0 and later are licensed under the **Functional Source License 1.1 with the Apache 2.0 future license** (FSL-1.1-ALv2). In plain words:

- **Internal use is allowed.** Your organisation may install, run, change and redistribute Milvaion for its own purposes, including production use, at no cost. Every feature is included; there is no paid edition.
- **What is not allowed** is a *competing use*: selling Milvaion, or offering it to others as a commercial product or hosted service that substitutes for it or offers substantially the same functionality.
- **Each version becomes Apache-2.0 two years after its release.** The version you install today is guaranteed to be Apache-2.0 licensed two years from its release date, with no further conditions.
- **The source is always available.** Every release is published as source on GitHub. You can build, patch and run it yourselves without Milvasoft. Together with the two-year Apache conversion, this gives you what a software escrow agreement usually provides: if the vendor disappears, you still have the code and the right to keep using and changing it.
- Versions before 2.0 keep their earlier license (Apache-2.0 for the repository, MIT for the NuGet packages).
- Code generated from the project templates is yours.

The full text is in [`LICENSE`](https://github.com/Milvasoft/milvaion/blob/master/LICENSE); the summary in [Upgrading to 2.0](40-upgrading-to-v2.md#license-fsl-11-alv2) is the same. Your legal team should read the license text itself; this page is not legal advice.

### Data Residency

Milvaion is self-hosted. All data (job definitions, execution history and logs, secrets, users, audit records) is stored in the PostgreSQL database you provide, and in Redis and RabbitMQ if you use them, all on infrastructure you choose. Nothing is sent to Milvasoft. Outbound connections happen only to destinations you configure: notification channels, identity providers, secret stores, AI providers (only after you add an AI connection), and whatever your jobs call.

### Operations

| Question | Answer |
|---|---|
| What does it need? | PostgreSQL 16, and either Redis 7 and RabbitMQ 3.x, or nothing else at all (the PostgreSQL-only mode). See [Deployment](07-deployment.md). |
| How do we install it? | Docker Compose (`deploy/compose/all-in-one.yml` or `standalone.yml`) or the [Helm chart](28-kubernetes-helm.md). |
| Can it run highly available? | Yes. Run several API instances; they share the schedule and claim work in the store. See [Scaling](09-scaling.md). |
| How do we monitor it? | Health endpoints, a Prometheus endpoint and built-in alerts. See the [runbook](43-operations-runbook.md#monitoring). |
| How do we back it up? | `pg_dump` plus the secrets. Tested procedure in the [runbook](43-operations-runbook.md#backup-and-restore). |
| How do upgrades work? | The API migrates the database on start. See the [runbook](43-operations-runbook.md#upgrades). |

### Support

- **Community:** GitHub issues on [Milvasoft/milvaion](https://github.com/Milvasoft/milvaion/issues), and this documentation.
- **From Milvasoft:** Milvaion is built by Milvasoft. For help with an evaluation, a migration, or a support arrangement with response times, contact info@milvasoft.com. No support tiers or prices are published in the repository; agree the terms directly.
- **Security issues:** info@milvasoft.com, not public issues.

### Exit Criterion

Security, legal and operations have no blocking finding, and an evaluation install (the all-in-one compose file is enough) has run for a few days.

**Rollback:** `docker compose down -v` on the evaluation install. Nothing else was touched.

## Phase 1: Shadow Mode

Milvaion observes; your scheduler executes. Nothing about how or when jobs run changes.

### Hangfire and Quartz.NET

The [external scheduler integration](18-external-scheduler.md) adds a listener to your existing scheduler. When the scheduler starts, it registers its jobs with Milvaion; each time a job runs, it reports the start, the end, the duration, the result and any exception. Milvaion records these as external jobs and occurrences, so you get the dashboard, history, metrics and alerts. It does not trigger, cancel, pause or edit external jobs: those buttons are disabled in the dashboard.

The integration is built so that it does not affect your scheduler: every listener call is wrapped so that an error is logged and swallowed, and it never waits for RabbitMQ. The start and end of each run go into an in-memory buffer and a local outbox file, and a background publisher sends them when the broker answers, in order. While Milvaion or its RabbitMQ is unreachable, your jobs run on time; when the broker is back, the runs of the outage arrive in Milvaion's history. See [External Scheduler: When RabbitMQ Is Unreachable](18-external-scheduler.md#when-rabbitmq-is-unreachable). Use the integration packages released after 11.3.1; 11.3.1 and earlier waited for the broker before and after every run (see [Rollback](#rollback)).

**Requirements.** The integration publishes to RabbitMQ, so Phase 1 needs the Redis and RabbitMQ installation (`deploy/compose/all-in-one.yml`, or the Helm chart with RabbitMQ). The PostgreSQL-only mode does not receive external jobs.

**Steps.**

1. Install Milvaion with `all-in-one.yml` or Helm. Give RabbitMQ a user for your application.
2. In the application that hosts your scheduler, add the package that matches your scheduler, in the version that matches your API (the 2.1 API goes with the 11.3 packages):

   ```bash
   dotnet add package Milvasoft.Milvaion.Sdk.Worker.Quartz     # Quartz.NET
   dotnet add package Milvasoft.Milvaion.Sdk.Worker.Hangfire   # Hangfire
   ```

3. Register it. Quartz.NET:

   ```csharp
   builder.Services.AddMilvaionQuartzIntegration(builder.Configuration);
   builder.Services.AddQuartz(q =>
   {
       q.UseMilvaion();   // the only change to your Quartz setup
       // your existing jobs and triggers, unchanged
   });
   ```

   Hangfire:

   ```csharp
   builder.Services.AddMilvaionHangfireIntegration(builder.Configuration);
   builder.Services.AddHangfire((sp, config) =>
   {
       // your existing storage and settings, unchanged
       config.UseMilvaion(sp);
   });
   ```

4. Configure the connection. Only the `Worker` section is new; your scheduler's own configuration is not touched:

   ```json
   {
     "Worker": {
       "WorkerId": "billing-quartz",
       "RabbitMQ": { "Host": "rabbitmq.internal", "Port": 5672, "Username": "billing", "Password": "", "VirtualHost": "/" },
       "Redis": { "ConnectionString": "redis.internal:6379", "Password": "" },
       "Heartbeat": { "Enabled": true, "IntervalSeconds": 5 },
       "ExternalScheduler": { "Source": "Quartz" }
     }
   }
   ```

   Supply the passwords through environment variables (`Worker__RabbitMQ__Password`, `Worker__Redis__Password`), not the file.

5. Deploy the application as you normally do. Its jobs appear under **Jobs** with an external badge, and the scheduler appears under **Workers**.
6. Set up alerting: route `JobExecutionFailed`, `ZombieOccurrenceDetected` and `WorkerDisconnected` to a channel your team watches (**Settings → Notification channels** and **Settings → Alert rules**, see [Alerting](19-alerting.md)). Set a **Zombie Timeout** on long external jobs in the dashboard; it is one of the few fields you can edit on an external job.

Make the change in a branch of the application you can revert with a normal deploy. Keep the package version pinned.

### Cron and Other Schedulers

Plain cron, Windows Task Scheduler and home-grown loops cannot report to Milvaion without code changes. Shadow them with **report-only jobs** instead: for each cron entry, create a Milvaion job on the same schedule that does no real work, only records that it would have run. Comparing its runs with the cron logs tells you whether Milvaion would have fired at the same times, and gives you the dashboards and alerts to try out.

An HTTP worker job that calls the API's own liveness endpoint is enough:

```yaml
# shadow/jobs.yaml
apiVersion: milvaion/v1
kind: JobList
items:
  - metadata: {name: shadow-nightly-export}
    spec:
      description: "Report-only twin of the 02:15 cron entry nightly-export.sh on batch01. Does no work."
      tags: [shadow, dry-run]
      worker: http-worker-01               # the worker id of the HTTP worker in the compose files
      jobName: HttpRequestSenderJob
      cron: "0 15 2 * * *"                 # cron: 15 2 * * *  (Milvaion adds seconds in front)
      jobData:
        url: http://localhost:5000/api/v1/healthcheck/live
        method: GET
```

```bash
milvaion apply -f shadow/ --managed-tag managed-by:shadow
```

- Milvaion cron has **six fields, seconds first**. Prefix `0 ` to a five-field cron line.
- Jobs run in **UTC** unless the job has a time zone. Cron runs in the host's time zone. Set `timeZone: Europe/Istanbul` (any IANA zone) in the YAML, `time_zone` in Terraform, or convert the hour.
- Replace `http://localhost:5000` with the address at which the HTTP worker reaches the API.
- If your jobs already have a dry-run flag, a better twin is the real job, run by a Milvaion worker with that flag set in `jobData`. Only do that when the dry run really writes nothing.

### What to Watch for 2–4 Weeks

Check these weekly with the team that owns the jobs:

| Check | Where | Healthy |
|---|---|---|
| Every job of the scheduler is listed | **Jobs**, filter on the external badge or the `shadow` tag | Same count as in the old scheduler |
| Every run is recorded | Occurrence history of a few jobs, against the old scheduler's own history | No gaps; durations match |
| Failures are seen | **Failures**, and the alert channel | Each failure in the old scheduler shows up once, with its exception |
| Alerts are useful | The alert channel | Each alert needed action, or the rule was changed. Count the alerts nobody acted on |
| Schedule accuracy (cron twins) | Occurrence start times against the cron log | Within a few seconds of the cron run |
| No effect on the old scheduler | Its own logs and run times | Unchanged from before Phase 1 |
| Load on Milvaion | [Runbook: Monitoring](43-operations-runbook.md#monitoring) | Health endpoints green, queues near zero |

### Exit Criterion

Four consecutive weeks (two for small installations) in which every job and run was visible, no run went missing, and the on-call team prefers the Milvaion dashboard and alerts to what they had.

### Rollback

Milvaion does not execute anything in this phase. The listener runs inside your scheduler, but it does not wait for Milvaion or RabbitMQ, so the order of the steps does not matter for your jobs:

1. **Remove the integration from the application** with a normal deploy: take out `UseMilvaion()` (and `AddMilvaion...Integration`), or the package. Your scheduler is then exactly as it was before Phase 1.
2. **Stop Milvaion** if you no longer need it. This can also come first: the application keeps running its jobs on time and keeps their events in its outbox (`Worker:OfflineResilience:LocalStoragePath`) until the integration is removed. Delete the outbox file (`external_events_<WorkerId>.db`) afterwards if you will not bring Milvaion back.
3. For cron twins: delete the jobs tagged `shadow` (filter on the tag on the Jobs page).

**Tested.** With the current integration, an automated test (`ExternalSchedulerBrokerOutageTests`, run on every build) puts a Quartz.NET scheduler and a Hangfire server in front of a broker that accepts connections and never answers. Every due run starts within 750 ms of its time, and when the broker comes back every start and end event arrives, in order.

The test below was made earlier on a local stack with the 2.1.0 sample image, whose integration packages (11.3.1) still waited for the broker. It shows what an older package does, and is the reason to upgrade the package before Phase 1. The sample Quartz.NET application (`milvasoft/milvaion-sample-quartz-worker:2.1.0`, a job every 10 seconds and one every 30 seconds) was connected to Milvaion 2.1.0 in shadow mode:

| Test | Result |
|---|---|
| Shadow mode | Both Quartz jobs appeared as external jobs with the tag `source:Quartz`, the application as a worker. Every run was recorded with its duration, and failed runs with the full exception. |
| API and workers stopped, RabbitMQ running, for about 5 minutes | Quartz ran every run on time (one every 10 seconds). After the API started again, all runs of those minutes were in the history: 6 per minute, no gap. |
| Whole Milvaion stack stopped, RabbitMQ included, for 4 minutes | Quartz kept running, but late: 7 of about 25 due runs of the 10-second job, 4 of 8 of the 30-second job. The listener logged `BrokerUnreachableException` and `Failed to publish occurrence event`. The runs of those minutes are missing from Milvaion's history; their log lines were kept locally and sent later. When RabbitMQ came back, Quartz caught up its misfired runs at once and returned to its schedule. |

So, with the 11.3.1 packages, Milvaion never changed **what** your scheduler ran, but with the broker gone it could change **when**. The packages released after 11.3.1 do not wait for the broker; with them, the last row reads: Quartz runs every run on time, and the runs of those minutes reach Milvaion's history when RabbitMQ is back. If you are stuck on 11.3.1, keep RabbitMQ available while the integration is deployed, and remove the integration first.

## Phase 2: Pilot

Milvaion now executes a few real jobs. Pick 1–3 jobs that:

- run often (hourly or more), so the pilot produces enough runs to judge;
- are not critical: a missed or late run is an annoyance, not an incident;
- are idempotent, or can be made so: running twice must be safe (see [Reliability: Idempotency](08-reliability.md#idempotency));
- fit a built-in worker (HTTP, SQL, e-mail) or a worker the team writes with the SDK.

A nightly report, a cache warm-up or a sync with an internal API are typical.

### Steps

1. Write the pilot jobs as YAML in the owning team's repository (see [Jobs as Code](29-jobs-as-code.md)), with `active: false`. Apply them and check them in the dashboard.
2. Run each one by hand once: `milvaion trigger <name> --follow`.
3. Cut over each job in one change window:
   1. Disable the job in the old scheduler **without deleting its code or configuration**: Quartz `PauseJob` (or a feature flag around its trigger), Hangfire a feature flag around its `AddOrUpdate` call plus `RecurringJob.RemoveIfExists`, cron by commenting out the line. Switching it back on must be a configuration change, not a code change.
   2. Set `active: true` in the YAML and apply.
4. Write down the cut-over time. The pilot clock starts here.

### Success Criteria

Agree these before the pilot starts and measure them over the whole pilot.

| Criterion | Measure | Target |
|---|---|---|
| Success rate | Completed runs / all runs, per job (**Reports** or job statistics) | At least the old scheduler's rate over the previous month; at least 99% for jobs that did not fail before |
| Schedule latency | Occurrence start minus scheduled time (**Upcoming Executions**, occurrence detail) | p95 under 5 seconds; no misfire alerts (`JobMisfired`) |
| Missed or duplicate runs | Occurrences per day against the cron expression | None |
| Alert noise | Alerts received / alerts that needed action | At least 80% actionable; no alert for an event that needed nothing |
| Operator effort | Time the on-call spent on the pilot jobs, from their log | Not more than before; every investigation started from the dashboard, not from server logs |
| Recovery | One planned API restart and one worker restart during the pilot | No lost run; the schedule continues (see [Reliability: Schedule Recovery](08-reliability.md#schedule-recovery-on-restart)) |

### Timeline

| Week | What |
|---|---|
| 1 | Production installation per the [runbook's Day-1 checklist](43-operations-runbook.md#day-1-production-checklist). Backups running and one restore tested. Pilot jobs written, applied inactive, run by hand. |
| 2 | Cut-over of the first job. Daily check of the criteria. |
| 3 | Cut-over of the other pilot jobs. Planned API restart. |
| 4–5 | Steady state. Planned worker restart. Weekly review. |
| 6 | Go / no-go for Phase 3 against the criteria. |

### Rollback

Per job, at any time:

1. Set the job inactive in Milvaion: `active: false` in the YAML and `milvaion apply`, or the switch on the job page.
2. Enable the job again in the old scheduler (resume, re-add, uncomment).
3. Check the old scheduler's next run time.

To stop all of Milvaion's dispatching at once, for example during an incident, use the **emergency stop** (**Monitoring → Emergency stop**, or `POST /api/v1/admin/jobdispatcher/stop?reason=...`). It stops every API instance from dispatching until you resume it. Runs missed while it is on are handled by each job's missed-run policy when you resume (by default one catch-up run; see [Scheduling: Missed runs](31-scheduling.md#missed-runs)), so switch the jobs inactive before you resume if they should not run again in Milvaion.

During the pilot, keep the old scheduler deployed, with its configuration and its storage (the Hangfire or Quartz database tables, the crontab file) unchanged apart from the disabled jobs.

**Rolling back every Milvaion job at once.** Stop dispatching first, switch the jobs off, then resume. The switch is one request: the **Disable all** action on the Jobs page (table view; it asks for confirmation), `milvaion jobs disable --all`, or `PUT /api/v1/jobs/active` with `{"isActive": false, "all": true}`. It needs the `ScheduledJobManagement.BulkSetActive` permission, works in the current project, leaves external Hangfire and Quartz.NET jobs alone and is recorded once in the activity log. `--tag` or `--worker` limit it to a team's or a worker's jobs.

```bash
milvaion export --kind all -o before-rollback.yaml     # optional: a snapshot to put back exactly
curl -X POST -H "X-ApiKey: $K" "https://milvaion.example.com/api/v1/admin/jobdispatcher/stop?reason=pilot-rollback"
milvaion jobs disable --all                              # or: --tag pilot, --worker billing-worker
curl -X POST -H "X-ApiKey: $K" https://milvaion.example.com/api/v1/admin/jobdispatcher/resume

# later, to undo
milvaion apply -f before-rollback.yaml                   # restores each job's own active state
# or, if every job should run again: milvaion jobs enable --all
```

Switch the jobs off before you resume: a resume runs the catch-up of runs missed while dispatching was stopped, and inactive jobs have none. Jobs switched back on resume at their next cron time; they are not caught up for the time they were off. `milvaion jobs enable --all` switches on every job, including ones that were off before the rollback, so prefer applying the snapshot or your job files.

**Tested.** On the local 2.1.0 stack with four Milvaion jobs running every 10 to 60 seconds (8 runs in the 30 seconds before):

| Step | Result |
|---|---|
| `POST /api/v1/admin/jobdispatcher/stop?reason=pilot-rollback-test` | `dispatcherEnabled: false` in `/api/v1/admin/system-health`; 0 runs in the next 40 seconds |
| All four jobs set inactive (at the time through exported YAML with `active: false`, before the bulk switch existed) | `Plan: 0 to create, 4 to update`; all four inactive. External Quartz.NET jobs were not touched and kept running |
| `POST /api/v1/admin/jobdispatcher/resume` | 0 runs in the next 40 seconds: inactive jobs stay quiet after the resume |
| `milvaion apply -f before-rollback.yaml` | `4 to update`; 6 runs in the next 30 seconds |

The bulk switch that replaces the YAML editing is covered by automated tests (`BulkJobActivationTests` for the API: selected, by tag, by worker, all, external jobs untouched, recurring jobs back at their next run; `TestJobsDisableAndEnable` for the CLI). It was not part of the run on the 2.1.0 stack above.

## Phase 3: Gradual Migration

Move the remaining jobs in batches, team by team, in order of increasing criticality. Repeat the pilot's cut-over and rollback for each batch.

### Projects per Team

Turn on [Projects](41-projects.md) (**Settings → Projects**, or `MilvaionConfig:Projects:Enabled`) and give each team a project. Each team then has its own jobs, history, secrets, notification channels and API keys, and its own Owner, Editor and Viewer members, mapped from SSO groups if you like. A worker on RabbitMQ serves every project; a worker on the [worker gateway](37-worker-gateway.md) serves the project of its key.

Before you move a team's jobs, check that every job has a worker: a job whose worker does not serve its project is marked **No worker** and stays queued (`GET /api/v1/workers/coverage`).

### Jobs as Code

Keep every migrated job in Git and apply it from CI, so that the definition in Git is the definition that runs, and a rollback is a revert:

- the [milvaion CLI](29-jobs-as-code.md#the-milvaion-cli) (`diff`, `apply --prune`, `export`), or
- the [Terraform provider](29-jobs-as-code.md#the-terraform-provider) (`milvaion_job`, `milvaion_workflow`).

Use one API key per project and per environment, and one `--managed-tag` per repository so one team's `--prune` cannot delete another team's jobs. Apply to a test installation first, then to production (see [Promoting from Test to Prod](29-jobs-as-code.md#promoting-from-test-to-prod)).

### Importers

From 2.2, Milvaion imports Hangfire recurring jobs, Quartz.NET triggers, crontab entries, Kubernetes CronJobs, n8n and Kestra workflows and Temporal schedules: it reads their exports, shows a plan of what converts, what needs attention and what cannot be imported, and creates the jobs and workflows in a project, with credentials turned into secret references. Hangfire, Quartz.NET and Temporal jobs come with C# stubs; their code still moves into a worker by hand. See [Importing from Other Schedulers](44-importing.md). On 2.1 and earlier, write the Milvaion YAML by hand.

Two more things help:

- Jobs that already report through the external scheduler integration are in Milvaion with their names and cron expressions. `milvaion export --include-external` writes them as YAML, a starting point for the new definitions (remove `external` and `externalJobId`, set `worker` and `jobName`).
- The shadow phase's history gives you the real durations to set `executionTimeoutSeconds` and `zombieTimeoutMinutes`.

### Exit Criterion

No active jobs left in the old scheduler for 30 days. Then remove the old scheduler and the external scheduler package, and archive its configuration.

### Rollback

As in the pilot, per batch. Keep the old scheduler installed, with its configuration, until the exit criterion is met. Export what Milvaion has before every batch, so the state before the batch can be put back with one apply:

```bash
milvaion export --kind all -o before-batch-7.yaml
```

## Who Does What (RACI)

R = responsible, A = accountable, C = consulted, I = informed.

| Activity | Platform / Ops | Security | Legal | Job-owning team | Engineering manager |
|---|---|---|---|---|---|
| Evaluation install | R | C | I | I | A |
| Security review | C | R, A | I | I | I |
| License review | I | I | R, A | I | C |
| Production installation and backups | R, A | C | | I | I |
| SSO, roles and projects | R | A | | C | I |
| Shadow mode (package and config in the app) | C | I | | R | A |
| Alert routing and noise review | R | | | C | A |
| Pilot job selection and success criteria | C | | | R | A |
| Pilot cut-over and rollback | C | | | R | A |
| Go / no-go after each phase | C | C | I | C | R, A |
| Batch migration (YAML, workers, cut-over) | C | | | R | A |
| Upgrades of Milvaion | R, A | I | | I | I |
| Incident response on Milvaion itself | R, A | C | | I | I |
| Removing the old scheduler | C | I | | R | A |

## Related Documentation

- [Operations Runbook](43-operations-runbook.md): sizing, monitoring, backup and restore, incidents, upgrades
- [External Scheduler Integration](18-external-scheduler.md): Hangfire and Quartz.NET in detail
- [Jobs as Code](29-jobs-as-code.md): the CLI and the Terraform provider
- [Projects](41-projects.md): several teams in one installation
- [Security](12-security.md): SSO, hardening and the security checklist
