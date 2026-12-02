# Milvaion 2.0.0 plan

Started 2026-12-02. Work lives on the `v2` branch. Each parallel session works in its own worktree on `v2-<stream>`, and the main session merges it into `v2` after review. At the end `v2` is merged into master and tagged `v2.0.0`. Until then master gets only 1.6.x fixes; a master push republishes the images, so no v2 code goes there.

The research and competitor comparison behind this plan: https://claude.ai/artifact/Dua9XgbREYvVqbRHA2jV6C

## Decisions (Buğra, 2026-12-02)

| # | Topic | Decision |
|---|---|---|
| 1 | Positioning | A job platform with workflows built on top. Not limited to .NET: any language through the worker SDKs, self-hosted. |
| 2 | Expression language | Small, deterministic and safe: paths, indexes, filters and a few functions. People who need real code use a worker. |
| 3 | Integrations | Six to eight hand-built connectors on top of the HTTP worker first, then automatic generation from OpenAPI. |
| 4 | Engine | Event driven, with several instances running at once (step claims). Breaking changes are acceptable in 2.0. |
| 5 | License | **FSL-1.1-ALv2**, worker SDKs included (Functional Source License, converts to Apache 2.0 after 2 years). Anyone can install and use it; selling it or offering it as a service is not allowed. Every feature is free. Not a SaaS. |
| 6 | Notifications | Built in: dashboard, e-mail (SMTP), Slack, Teams, Telegram, Google Chat. Notifike is an optional extra channel, never a requirement. |
| 7 | AI | Milvaion ships no model. Users connect their own AI providers in the panel. AI is in the whole product, not only in workflows. |
| 8 | Setup | Both: (a) an all-in-one compose with a setup wizard, (b) a Postgres-only standalone mode (Postgres for queue, locks and scheduling). RabbitMQ, Redis and Kafka stay as options. |
| 9 | SSO | Configurable at runtime from the UI (OIDC, LDAP/AD), with config files kept as a fallback, the way Notifike does it. |
| 10 | UI | Keep the current visual design. Make the technical improvements. |
| 11 | Mode | Do whatever it takes. Fix the bugs and the documentation mismatches first. |

## Workstreams

| Stream | Branch | Owns (files) | Content |
|---|---|---|---|
| **0. Main** | `v2` | LICENSE, VERSION, CI, `docs/portaldocs`, release notes, contracts | FSL; `v2` CI trigger; contracts (below); documentation sweep; job search (API + UI); integration and merges; v1 to v2 upgrade guide |
| **A. Workflow engine** | `v2-engine` | `WorkflowEngineService`, `Features/Workflows`, workflow domain/JSON models, migrations for these | Bugs (wildcard, ContinueOnFailure, silent conditions and mappings, unprefixed mappings, doc mismatches). Expression language and validation. Per-step retry, timeout and error port. Rerun from step and run again with the same input. Wait, wait-until and wait-for-event/callback. Approval node with audit. For-each, sub-workflow, switch, any-of and N-of join. Concurrency, overlap policy and cron time zone. Draft/publish, diff, restore, editing while running. Webhook trigger and input schema. Event-driven multi-instance engine. Payload offload. SLA alerts. Git export/import (CLI). |
| **B. Workflow UI** | `v2-workflow-ui` | `pages/Workflows/**`, `components/TriggerWorkflowModal*` | One editor (the form editor goes). Palette. Three-column node panel (input, parameters, output) with live expression preview. Execute step and pinned data. Run view on the editor canvas with a log panel and Gantt. SignalR updates. Diff and restore. Approvals inbox. Unsaved-changes guard. Full undo history. Auto layout. Notes. React Flow v11 to `@xyflow/react` v12. Large JSON is rendered in chunks with a virtualized viewer. Expression previews are evaluated by the API, so there is no second expression engine in the UI. (The technical UI proposals were accepted on 2026-12-02.) Starts with the UI-only parts and adds the rest as stream A's API contracts land. |
| **C. AI** | `v2-ai` | new `Features/Ai`, `Services/Ai`, `src/Workers/AiWorker`, the assistant UI | AI connections in the panel (provider, model list, key in secrets), used by both the worker and the assistant. Assistant across the product: a chat panel that uses the MCP tools in process, with confirmation before any write. Failure analysis on the occurrence page. Create jobs and workflows from natural language (shown as a diff, applied only after approval). Summaries of reports and logs. Workflows exposed as MCP tools. Durable AI agent step (tools are jobs, workflows and MCP servers, with per-tool approval). Cost and budget per run, workflow and project. Evals. |
| **D. Identity and notifications** | `v2-identity` | Auth/OIDC services, new SSO settings UI, alerting channels | SSO (OIDC, LDAP/AD) configured at runtime from the UI, encrypted, with role mapping and config fallback. Notification channels configured from the UI (SMTP, Slack, Teams, Telegram, Google Chat, optional Notifike). Approval links: single use, time-limited, signed. |
| **E. Standalone and setup** | `v2-standalone` | transport, lock and scheduling abstractions, the Postgres provider, `deploy/` | Postgres transport (SKIP LOCKED, LISTEN/NOTIFY). Postgres implementations of the lock and scheduling store. Standalone mode with a single `docker run` and only Postgres. All-in-one compose. First-run setup wizard (admin, AI connection, channels). Helm update. |

Order:
1. Main writes the contracts and opens the branch. Then A, C, D and E start in parallel.
2. B starts with the UI-only work and switches to the new API as A's contracts arrive.
3. A uses E's lock and queue abstractions. Until they land it keeps the current Redis implementation behind the same interface.

## Contracts (written by main before the streams start, `docs/v2/contracts.md`)

- Workflow definition v2 JSON schema: node types, ports, per-step policies, input schema, expression placement.
- Expression language grammar and function list, with one shared implementation used by the engine and by the UI preview (the API evaluates the preview; no second implementation in JS).
- Interfaces: `IDistributedLock`, `IJobTransport` (already exists, check it), `IScheduleStore`, `IWorkflowStepClaim`.
- AI connection model and an `IAiClient` the API can use for the assistant.
- Notification channel model and the `INotificationChannel` interface, shared by alerting and approvals.
- Endpoint naming and the breaking-change list for 2.0, which feeds the upgrade guide.

## Rules for every stream

- Use the v2 contracts. A change to a contract goes through main.
- Every feature ships with tests (unit and, where the database matters, integration) and portaldocs updates in the same branch.
- No Claude attribution in commits. Never write secret values anywhere.
- Never trigger real AI calls against paid providers in tests. Use a fake provider.
- Keep the UI's visual language. Technical changes only.

## Open checks

- `fix/oidc-role-mapping` and `fix/oidc-session-refresh` show commits not in master (2026-11-10). Check whether they were merged some other way before stream D starts.
- The Kafka transport branch is merged (0 commits ahead). Stream E builds on that transport abstraction.
