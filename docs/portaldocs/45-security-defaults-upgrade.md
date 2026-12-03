---
id: security-defaults-upgrade
title: "Upgrade Note: Safer Defaults"
sidebar_label: "Upgrade Note: Safer Defaults"
sidebar_position: 135
description: "Defaults that changed after the December 2026 security review, what each one can break in an existing installation, and the setting that restores the earlier behaviour."
keywords: [milvaion upgrade, security defaults, http worker private networks, cors, metrics, sql worker read-only]
---

# Upgrade Note: Safer Defaults

The release after 2.1.0 closes the findings of an independent security review. Most fixes change nothing you can see. The ones below change a default, so an installation that relied on the old behaviour has to opt out explicitly. Each entry says what you may notice and the setting that restores the earlier behaviour.

## API

| Change | What you may notice | Restore the earlier behaviour |
|--------|---------------------|-------------------------------|
| `/api/metrics` answers only loopback and private networks, and never a request that came through a reverse proxy | A Prometheus outside those networks, or one scraping through an ingress, gets 404 | `MilvaionConfig__OpenTelemetry__ScrapeAllowedNetworks__0=0.0.0.0/0` and `__1=::/0`, or list your scraper's network ([OpenTelemetry](06-configuration.md#opentelemetry)) |
| `/api/metrics` returns metrics again (the Prometheus exporter is now 1.21.0-beta.1; 1.14.0-beta.1 answered with an empty body) | Dashboards fill up again | - |
| CORS: the shipped default policy is `SameOrigin` instead of `AllowAll` | A browser app on another origin can no longer call the API | `Cors__DefaultPolicy=AllowAll`, or add a policy that lists that origin ([CORS](06-configuration.md#cors-and-security-headers)) |
| Security headers on every response (`X-Frame-Options: DENY`, `frame-ancestors 'none'`, `nosniff`, `Referrer-Policy: no-referrer`) | The panel cannot be shown in an iframe of another site | `MilvaionConfig__SecurityHeaders__Enabled=false` |
| A request with both a bearer token and an `X-ApiKey` header is refused with 400 | A client that sent both, by accident, fails | Send only one of them |
| `IsExternal` and `ExternalJobId` are ignored in a create job request | Only Quartz and Hangfire workers create external jobs, as documented | - |
| A user with `UserManagement.Update` cannot change a user who holds instance permissions the caller lacks | A help desk role can no longer reset the password of a stronger administrator | Give the caller those permissions, or let a super admin do it |
| The MCP `cancel_occurrence` and `cancel_workflow_run` tools ask for `ScheduledJobManagement.Cancel` and `WorkflowManagement.Update`, like the REST endpoints | An MCP key with only `Trigger` cannot cancel any more | Grant the permission the REST endpoint asks for |

## HTTP Worker

| Change | What you may notice | Restore the earlier behaviour |
|--------|---------------------|-------------------------------|
| `HttpWorker:Security:BlockPrivateNetworks` is `true` | Jobs that call internal services, `localhost` or the cloud metadata endpoint fail with "not allowed on this worker" | List the internal ranges in `AllowedCidrs` (preferred), or set `BlockPrivateNetworks` to `false` |
| `AllowIgnoreSslErrors`, `AllowThumbprintCertificates` and `AllowProxy` are `false` | Jobs that set `ignoreSslErrors`, a certificate thumbprint or a proxy fail at once | Set the option you need to `true` |
| URLs in the occurrence log have no user info, query values are `***`, path and query parameter values are not logged | Less detail in the log | Not configurable; the request itself is unchanged |

See [Worker Security Settings](14-http-worker.md#worker-security-settings).

## SQL Worker

| Change | What you may notice | Restore the earlier behaviour |
|--------|---------------------|-------------------------------|
| A `ReadOnly` connection runs every query in a read-only transaction that is always rolled back; more statements and functions are refused | A "read-only" query that wrote, or that used `SET`, `DECLARE`, `PRINT`, `dblink`, `set_config` and similar, now fails | Use a connection without `ReadOnly` for jobs that must write |
| The image's sample `MilvaionDatabase` connection is read-only, without stored procedures, with a placeholder `milvaion_readonly` user | Jobs that wrote through it fail | `SqlExecutorConfig__Connections__MilvaionDatabase__ReadOnly=false` (not recommended: give the SQL worker its own database user instead) |

The actual boundary of a read-only connection is a database user that can only read. See [Read-only connections](15-sql-worker.md#read-only-connections).

## Email Worker

| Change | What you may notice | Restore the earlier behaviour |
|--------|---------------------|-------------------------------|
| `fromEmail` must be the configuration's `DefaultFromEmail` or in `AllowedFromAddresses` | Jobs that send from another address fail | `AllowFromOverride: true` on the SMTP configuration |
| At most 100 recipients per mail (`MaxRecipients`) | Large Bcc lists fail | `MaxRecipients: 0` |
| Sender, routing, DKIM/ARC and MIME headers are refused in `customHeaders` | Jobs that set `From`, `Sender` or `Reply-To` as a custom header fail | Use the job's `fromEmail`, `fromName` and `replyTo` fields |

## Command Worker

| Change | What you may notice | Restore the earlier behaviour |
|--------|---------------------|-------------------------------|
| A parameter without a `Pattern` may not start with `-` | Jobs passing negative numbers or options through such a parameter fail | Give the parameter a `Pattern`, or set `AllowLeadingDash: true` |
| Commands no longer inherit `Worker__*`, `ConnectionStrings__*` and credential-like variables | A script that read the worker's own settings or a `*_TOKEN` variable from the environment does not see it | Set it in the command's `Environment`, or set `InheritedVariableDenyList` to `[]` |

## Status Messages

The API ignores a worker status message whose job id is not the occurrence's job, or whose worker id is not the worker the occurrence was dispatched to. A worker that reports under a different `WorkerId` than the job names (for example after renaming a worker while jobs were running) has its updates ignored until the occurrence is retried.

## Releases

Docker images are signed with cosign (keyless). GitHub releases carry an SBOM, the packaged Helm chart and signed checksums; CLI releases carry an SBOM and signed checksums. See `.github/DOCKER_SECURITY.md` for the verify commands.
