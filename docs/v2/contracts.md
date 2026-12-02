# Milvaion 2.0.0 contracts

Shared shapes the streams in [PLAN.md](PLAN.md) build against. The owning stream implements a contract; every other stream only consumes it. A change goes through the main session, which edits this file on `v2`.

## 1. Workflow definition v2 (owner: engine)

`WorkflowDefinition` gets `SchemaVersion` (2), `InputSchema` (JSON Schema, optional), `Steps`, `Edges`, `Notes`. A definition without `SchemaVersion` is v1 and is upgraded in memory on read; the database is upgraded by a migration.

Step fields: `Id`, `Key` (unique slug, `^[a-z][a-z0-9_]{0,49}$`, the name expressions use), `NodeType`, `StepName`, `JobId`, `Config` (JSON object, shape depends on `NodeType`), `Input` (JSON with expressions, replaces `DataMappings` and `JobDataOverride`), `Policy`, `PositionX/Y`.

| NodeType | Config | Output ports |
|---|---|---|
| Task | none (`JobId` on the step) | `success`, `error` |
| Condition | `expression` | `true`, `false` |
| Switch | `cases: [{ port, expression }]` | each case port, `default` |
| Merge | `mode: all / any / count`, `count` | `out` |
| Delay | `seconds` or `until` (expression) | `out` |
| WaitForEvent | `eventName`, `correlation` (expression), `timeoutSeconds` | `received`, `timeout` |
| Approval | `title`, `message`, `form` (JSON Schema), `approverRoles`, `allowLinkDecision`, `channels`, `timeoutSeconds` | `approved`, `rejected`, `timeout` |
| ForEach | `items` (expression), `workflowId` or `steps`, `maxParallelism`, `onItemError: fail / continue` | `done`, `error` |
| SubWorkflow | `workflowId`, `version` (optional) | `success`, `error` |
| Agent | defined by the AI stream in section 5 | `success`, `error` |

`Policy`: `maxAttempts`, `backoff: fixed / exponential`, `backoffSeconds`, `maxBackoffSeconds`, `timeoutSeconds`, `retryOn` (`any`, `transient`). A permanent job error is never retried. When a step has a policy, the engine owns the retries and the worker's own retry is off for that occurrence.

An edge from `error` handles the failure: the run does not fail because of that step. Without an `error` edge the workflow's failure strategy applies.

Workflow fields added: `TimeZoneId`, `MaxConcurrentRuns`, `OverlapPolicy` (`Allow`, `Skip`, `Queue`), `DeadlineSeconds`, `DraftDefinition`, `PublishedVersion`, `ExposeAsTool`.

Fixes that come with it: an expression or input that does not parse is rejected on save with the step and field in the error; one that fails at run time fails the step. Nothing defaults to `true` or is skipped silently.

## 2. Expressions (owner: engine)

`{{ … }}` inside any string of `Input` or `Config`. A string that is exactly one expression keeps the value's JSON type; otherwise the results are concatenated as text.

- Roots: `input`, `steps.<key>.result`, `steps.<key>.status`, `steps.<key>.error`, `run.id`, `run.startedAt`, `item`, `index` (ForEach only).
- Paths: `.name`, `["name"]`, `[0]`, `[-1]`, `[*]`, `[?(expr)]`.
- Operators: `== != > >= < <= && || ! + - * / % ??` and `cond ? a : b`.
- Functions: `length, lower, upper, trim, replace, split, join, contains, startsWith, endsWith, substring, first, last, map, filter, sum, min, max, avg, sort, unique, keys, values, toJson, fromJson, toNumber, toString, default, now, formatDate, addSeconds, base64, sha256, uuid`.
- `{{secret:name}}` stays as it is. It is resolved at dispatch, is never evaluated by the expression engine, and never appears in a preview.
- Only upstream steps may be referenced; checked on save. Limits: 10 000 evaluation steps, 1 MB result.

Implementation: `Milvaion.Application/Workflows/Expressions`. Preview: `POST /workflows/expressions/preview` with `{ template, context }`, answers `{ value, type, error }`. The UI has no evaluator of its own.

## 3. Runs, engine, triggers (owner: engine)

- `WorkflowStepRun` table: run, step key, iteration, attempt, status, input, output or `PayloadRef`, error, times, `ClaimedBy`, `ClaimExpiresAt`, `WakeAt`. Virtual nodes are stored too.
- Progress is driven by events (occurrence finished, timer due, event received, approval answered). Claim with `FOR UPDATE SKIP LOCKED`; a sweep every 30 s recovers expired claims. Any number of API instances may run it.
- `IWorkflowEngineSignal.RunChangedAsync(runId)` wakes the engine. `WorkflowRunUpdated` goes out over SignalR on every change, with run id, status, step key, step status.
- Payloads over 256 KB go through `IPayloadStore` (database by default, S3-compatible optional).

Endpoints, all under `/workflows`: `POST workflow/publish`, `POST workflow/restore`, `GET workflow/diff`, `POST workflow/step/execute`, `POST runs/rerun`, `POST runs/rerun-from`, `POST events`, `PATCH approvals`, `POST approvals/respond`, `GET|POST workflow/triggers`, `GET workflow/export`, `POST workflow/import`.
Webhook: `POST /hooks/{token}`, HMAC or bearer, optional synchronous response.

## 4. Infrastructure abstractions (owner: standalone)

The existing interfaces are the seams and keep their members; they move from `Interfaces/Redis` to `Interfaces/Coordination` and lose the `Redis` prefix: `ILockService`, `ISchedulerStore`, `IStatsStore`, `IWorkerStore`, `ICancellationBus`. New: `IKeyValueStore` and `ISignalBus`, for what used Redis directly. Two implementations: Redis and Postgres. `MilvaionConfig:Coordination:Type` is `Redis` (default) or `Postgres`.

`IJobPublisher`, `IMessageConsumerTransport` and `IMessageTransportInitializer` stay. `MessageTransportType` gains `Http` (workers only) and `Postgres`: a queue table, `SKIP LOCKED`, `LISTEN/NOTIFY`, dead letters. `Transport:Type` and `Coordination:Type` are independent.

Workers in standalone mode do not touch the database. They connect to the API over HTTP with an API key (`/worker-gateway`: register, heartbeat, long-poll lease, ack/nack, logs, status, cancellation). The key needs `WorkerGateway.Connect`, and its worker gets jobs of the key's own project only. The .NET SDK gets the `Http` transport first; the other SDKs follow. RabbitMQ and Kafka workers are unchanged.

## 5. AI (owner: ai)

- `AiConnection` (project scoped): name, provider (`Anthropic`, `OpenAI`, `OpenAICompatible`, `Gemini`), base URL, default model, models, secret name, input/output price per million tokens, enabled. The key is a project secret; the API never returns it. Creating a connection, or changing its provider, base URL or secret, also requires `SecretManagement.Update`, because a connection decides where a secret is sent.
- `IAiClient` in the shared project `src/Milvaion.Ai` (referenced by Application and by the worker, which cannot reference Application): `CompleteAsync` and `StreamAsync`. The provider code moves there from `AiWorker`. `AiConfig` in appsettings stays as a fallback for the worker.
- `AiUsage` table: connection, model, tokens, cost, source (`worker`, `assistant`, `agent`, `eval`), project, workflow run and step or occurrence. `AiBudget`: scope (project, workflow), period, limit, action (`warn`, `stop`).
- The assistant calls the MCP tools in process as the signed-in user, with that user's permissions. Read-only tools run; any other tool waits for the user's confirmation in the UI.
- Agent node: `connection`, `model`, `instructions`, `tools` (jobs, workflows, MCP servers), `maxTurns`, `approveTools`. Each model and tool call is stored as a step iteration, so a restart continues from the last one.
- Tests use a fake `IAiClient`. No test or CI run calls a paid provider.

## 6. Identity and notifications (owner: identity)

- `IdentityProvider` table: type (`Oidc`, `Ldap`), name, enabled, settings as encrypted JSON (uses `ISecretCipher`), role mappings. Settings shapes are today's `OidcOptions` and `LdapOptions`. Several OIDC providers may be active. A provider in config shows in the UI as read-only; a database provider with the same name wins. Changes apply without a restart. A `test` action checks a provider before it is enabled. Password login for the root user always works.
- `NotificationChannel` table: type (`Email`, `Slack`, `Teams`, `Telegram`, `GoogleChat`, `Crewhall`, `Notifike`, `Webhook`), name, encrypted settings, enabled, project or global. Config channels work as today. `INotificationChannel.SendAsync(NotificationMessage)` is used by alerting and approvals; `NotificationMessage` has title, body, severity, link and actions. The panel is always on. Notifike is never required.
- Approval links: signed, single use, expire with the approval, and open a confirmation page. A GET never approves anything, because link previews fetch URLs. Deciding needs a signed-in user with an approver role, unless the Approval node sets `allowLinkDecision` (default off), in which case the audit records the link and where it was sent.

## 7. Job search (owner: main)

`PATCH /jobs`: `searchTerm` matches every word in the name, description, tags, job type or external id; `lastStatus` filters on the most recent execution. Worker, type, tag, active, source and schedule filters already exist as criteria. Left for later: search in job data (jsonb needs a cast), next run range (kept in the scheduler store) and a trigram index (`pg_trgm` needs rights an installation may not have).

## Merge rules

- Each stream merges `v2` into its branch before handing over, and the whole unit and integration suite passes.
- EF migrations: at hand-over the stream removes its own migrations, merges `v2`, and adds them again as one migration, so `MilvaionDbContextModelSnapshot` never conflicts. Raw SQL migrations for tables outside the EF model (the Postgres coordination and transport tables) are kept and only renumbered. Streams hand over one at a time.
- `App.jsx`, the layout menu, `PermissionCatalog` and the resx files are edited by every stream. Append only, no reordering.
- Breaking changes go in `docs/v2/breaking/<stream>.md`. Main builds the upgrade guide from them.
- Streams do not touch `VERSION`, `Chart.yaml` versions, `LICENSE`, tags, master or any server.
