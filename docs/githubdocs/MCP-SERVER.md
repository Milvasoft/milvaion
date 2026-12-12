# MCP Server

This document covers the internals of Milvaion's Model Context Protocol server and the api key authentication it depends on. For user-facing setup instructions see the [MCP Server](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/mcp-server) and [Api Keys](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/api-keys) portal docs.

## Table of Contents

- [Overview](#overview)
- [Api Key Authentication](#api-key-authentication)
- [MCP Server Wiring](#mcp-server-wiring)
- [Authorization Inside Tools](#authorization-inside-tools)
- [Adding a Tool](#adding-a-tool)
- [Design Decisions](#design-decisions)
- [Testing](#testing)

---

## Overview

Milvaion is an MCP **server**: it exposes its own data as tools that an MCP client (Claude Code, Cursor, Copilot) can call. Milvaion never talks to a language model and holds no model provider credentials.

```text
MCP client                Milvaion.Api
    │
    │  POST /mcp  (JSON-RPC, X-ApiKey header)
    ▼
ApiKeyAuthenticationHandler ──▶ ApiKeyStore (Redis cache ─▶ Postgres)
    │  ClaimsPrincipal with permissions as role claims
    ▼
MapMcp endpoint  ──▶  tool method  ──▶  McpPermissionGuard.Require(...)
                                            │
                                            ▼
                                        IMediator ──▶ existing CQRS query
```

### Source Layout

| Path | Contains |
|------|----------|
| `src/Milvaion.Api/Mcp/MilvaionJobTools.cs` | Job and occurrence tools, including CRUD |
| `src/Milvaion.Api/Mcp/MilvaionOpsTools.cs` | Worker, workflow and dashboard tools |
| `src/Milvaion.Api/Mcp/MilvaionDiagnosticsTools.cs` | Dead letter failures and the activity log |
| `src/Milvaion.Api/Mcp/MilvaionInsightTools.cs` | Metric reports, infrastructure health, configuration |
| `src/Milvaion.Api/Mcp/MilvaionPrompts.cs` | Prompt templates for diagnosis workflows |
| `src/Milvaion.Api/Mcp/McpPermissionGuard.cs` | Per-tool permission enforcement |
| `src/Milvaion.Api/AppStartup/McpExtensions.cs` | Registration and endpoint mapping |
| `src/Milvaion.Api/Utils/ApiKeyAuthenticationHandler.cs` | Authentication scheme |
| `src/Milvaion.Api/Utils/KeyHelper.cs` | Key generation and signature validation |
| `src/Milvaion.Api/Services/ApiKeyStore.cs` | Cached key lookup and cache invalidation |
| `src/Milvaion.Api/Services/ApiKeyGenerator.cs` | `IApiKeyGenerator` implementation |
| `src/Milvaion.Application/Features/ApiKeys/` | Api key CQRS features |
| `src/Milvaion.Application/Features/Workflows/GetWorkflowRunAnalysis/` | Flattened workflow run, see [Design Decisions](#design-decisions) |
| `src/Milvaion.Application/Features/MetricReports/GetMetricReportSummaryList/` | Report metadata without payloads |

Dependency: `ModelContextProtocol.AspNetCore`.

---

## Api Key Authentication

### Key Format

A key is a JWT signed with `MilvaionConfig.ApiKey.Secret` (HMAC-SHA256), carrying:

| Claim | Meaning |
|-------|---------|
| `jti` | Id of the `MilvaionApiKey` record |
| `kv` | Version of the signing secret |
| `exp` | Expiry, omitted for keys that never expire |

The key itself is **never persisted**. Only `MaskedKey` — the trailing characters — is stored, purely so a user can match a listed key against the one in their configuration.

### Why a Record Lookup

Signature validation alone would be enough to prove a key is authentic, but a self-contained token cannot be revoked. Authentication therefore always resolves `jti` to a `MilvaionApiKey` row and checks `RevokedAt`, `ExpiresAt` and `KeyVersion` before accepting the request.

That lookup is cached in **Redis**, not in process memory. With several API replicas an in-process cache would leave a revoked key working on every replica that did not happen to handle the revoke request. `RevokeApiKeyCommandHandler` and `DeleteApiKeyCommandHandler` call `IApiKeyCacheInvalidator.InvalidateAsync` so revocation takes effect immediately across the cluster.

If Redis is unavailable, `ApiKeyStore` falls back to the database rather than failing authentication — a cache outage should not lock every integration out.

### Permissions as Role Claims

`AuthAttribute` derives from `AuthorizeAttribute` and matches on `Roles`. `ApiKeyAuthenticationHandler` therefore emits each granted permission as a `ClaimTypes.Role` claim, exactly as the login token does:

```csharp
claims.AddRange(apiKey.Permissions.Select(p => new Claim(ClaimTypes.Role, p)));
claims.Add(new Claim(GlobalConstant.UserTypeClaimName, nameof(UserType.Manager)));
```

The consequence is that **every existing `[Auth(PermissionCatalog...)]` attribute already works for api key callers** with no change. Had this been implemented as an action filter instead of an authentication scheme, authorization would have had to be reimplemented separately for machine callers.

The default authorization policy names both schemes:

```csharp
options.DefaultPolicy = new AuthorizationPolicyBuilder(
        JwtBearerDefaults.AuthenticationScheme,
        ApiKeyAuthenticationDefaults.AuthenticationScheme)
    .RequireAuthenticatedUser()
    .Build();
```

### LastUsedAt Throttling

`LastUsedAt` would otherwise mean a database write on every request. `ApiKeyStore.ShouldWriteLastUsedAsync` uses a Redis `SET ... NX EX` as both throttle and lock: whoever sets the key owns that interval. Default interval is five minutes, configurable through `ApiKeyAuthenticationOptions.LastUsedWriteInterval`.

Failures here are swallowed and logged. Bookkeeping must never fail an otherwise valid request.

### `ApiAuthAttribute`

`[ApiAuth]` restricts an endpoint to api key callers only, for endpoints that should not be reachable from a browser session. `[Auth]` accepts both. All parsing and validation lives in the authentication handler; the attribute only selects the scheme and applies the permission requirement.

---

## MCP Server Wiring

Registration is in `McpExtensions.AddMilvaionMcp`:

```csharp
services.AddMcpServer(options => { /* ServerInfo, ServerInstructions */ })
        .WithHttpTransport(options => options.Stateless = true)
        .WithToolsFromAssembly();
```

`WithToolsFromAssembly` discovers every `[McpServerToolType]` class and registers each `[McpServerTool]` method. Tool classes are resolved from DI per request, so constructor injection of scoped services works.

Mapping is in `McpExtensions.MapMilvaionMcp`:

```csharp
app.MapMcp("/mcp").RequireAuthorization();
```

> **Ordering matters.** `MapMilvaionMcp()` must be called before `MapFallbackToFile("index.html")` in `Program.cs`, or the SPA fallback swallows `/mcp`.

### ServerInstructions

`ServerInstructions` is sent to the client at initialize and shapes how the model uses the server. Milvaion's explains the job/occurrence distinction, steers diagnosis towards `list_failures` rather than `list_occurrences`, and tells the model to confirm before triggering anything. In practice this affects tool selection accuracy more than any individual tool description.

---

## Authorization Inside Tools

MCP tools are not MVC actions, so `[Auth]` never runs for them. Authentication is still enforced at the endpoint, but the per-permission check has to happen in the tool body:

```csharp
_guard.Require(PermissionCatalog.ScheduledJobManagement.List);
```

`McpPermissionGuard` reads `HttpContext.User`, honours `App.SuperAdmin`, and throws `McpException` otherwise. The message names the missing permission on purpose — an agent told exactly what it lacks stops retrying and can report something actionable.

`Has(permission)` is available for trimming optional detail out of a response instead of failing the whole call.

---

## Adding a Tool

1. Add a method to an existing `[McpServerToolType]` class, or create a new one — `WithToolsFromAssembly` finds it either way.
2. Call `_guard.Require(...)` **first**, before any work.
3. Delegate to the existing MediatR query or command. Do not reimplement data access; a change to filtering or projection should show up identically in the dashboard, the REST API and MCP.
4. Write a `[Description]` aimed at a model, not a developer: say when to reach for this tool rather than another one.
5. Add XML docs to match the rest of the codebase.

```csharp
/// <summary>
/// Gets scheduled jobs.
/// </summary>
/// <param name="searchTerm">Free text search over job names and types.</param>
/// <param name="cancellationToken"></param>
/// <returns>Paged job list with the total count.</returns>
[McpServerTool(Name = "list_jobs")]
[Description("Lists scheduled jobs in Milvaion. Use this to find a job's id before calling other tools.")]
public async Task<object> ListJobsAsync(
    [Description("Optional free text search over job names and types.")] string searchTerm = null,
    CancellationToken cancellationToken = default)
{
    _guard.Require(PermissionCatalog.ScheduledJobManagement.List);
    ...
}
```

### Conventions

- **Tool names** are `snake_case` and verb-first: `list_jobs`, `get_occurrence`, `trigger_job`.
- **Annotations are mandatory.** Set `ReadOnly = true` on anything that only reads, `Destructive = true` on anything irreversible, `Idempotent = true` on state setters. Clients use these to decide what to auto-approve; an unannotated destructive tool looks identical to a list call.
- **Filter, do not paginate.** Every list tool should expose the filters a person would reach for - id, status, owner, date bounds - built through `BuildDateRangeCriterias`, `AddEqualityCriteria` and `ToFilterRequest` in `MilvaionJobTools`. Making the model page through thousands of rows to find ten is slow and expensive.
- **Sort explicitly.** The handlers do not all default their sort order, so a query without `Sorting` returns rows in whatever order the plan produces. Match whatever the dashboard sends for the same list, or the model and the user will be looking at different data.
- **Bound the response.** Anything that can grow without limit - logs especially - needs a cap and a note saying it was truncated. Blowing the context window is a silent failure: the answer just gets vague and expensive.
- **Page sizes** are clamped to `_maxPageSize` (100). A model asking for 10,000 rows should get 100, not an error.
- **Not-found** throws `McpException` with a message naming the id, rather than returning null.
- **Write tools** require their own permission and never bypass domain safeguards — `trigger_job` always dispatches with `Force = false`.
- **Attribution**: anything with a side effect stamps the calling key into the reason, so history distinguishes machine from human.

---

## Design Decisions

### Why stateless HTTP transport

Milvaion is routinely deployed with several API replicas behind a load balancer. Stateful mode would require sticky sessions. Stateless rules out server-to-client requests (sampling, elicitation, roots), none of which these tools need.

### Why `update_job` takes plain arguments

`UpdateScheduledJobCommand` uses `UpdateProperty<T>` to separate "not supplied" from "set to null". Exposing that shape to a model would mean asking it to emit `{"value": "...", "isUpdated": true}` per field, which is both awkward to describe and easy to get wrong.

The tool takes nullable plain arguments instead and builds the wrappers in C#: null means unchanged. The cost is that a field cannot be cleared through MCP. That asymmetry is deliberate — a model accidentally blanking a cron expression is a worse outcome than not being able to blank one on purpose.

### Why `set_job_active` exists separately

Pausing a job is the most common intervention during an incident and it should not require a partial update payload. A dedicated tool also gives the description room to steer the model towards pausing rather than deleting, which is what users almost always mean by "stop this job".

### How workflow authoring is shaped

`create_workflow` and `update_workflow` take the graph as steps plus edges joined by `tempId`, the same payload the visual builder sends. A graph can be syntactically valid and semantically wrong, so both descriptions tell the model to show the intended flow first, and `update_workflow` replaces steps and edges only as a pair. Settings follow the `update_job` pattern: nullable plain arguments, null means unchanged. That covers `failureStrategy`, `maxStepRetries`, `maxRetryAfter` (how many times a step may defer itself with a retry-after error per run before the deferral counts as an ordinary failure) and `timeoutSeconds`. `get_workflow` and `list_workflows` return `maxRetryAfter`, so a model can read the current limit before changing it.

`update_workflow_step` changes one step without the rest of the graph: the step's key plus only what changes. `input` and `config` are merged into the stored ones as a JSON merge patch (RFC 7386), so `{"Code": "..."}` changes the code and keeps every other property; null removes one. The tool reads the definition itself and sends every other step back as stored. That matters for the in-app assistant, which refuses arguments that contain a secret reference: with `update_workflow` it would have to repeat a `{{secret:...}}` of another step and could not save at all. The confirmation shows the step's fields before and after the merge.

### Why the write tools are shaped around intent

Rather than mirroring the REST surface one-to-one, the write tools are named after what a person wants: `set_job_active` rather than a generic update, `resolve_failures` rather than an update with six optional fields. Narrow tools are easier for a model to select correctly and give far less room for it to do something adjacent to what was asked.

### Why tools delegate to MediatR

Every tool sends an existing query. This keeps filtering, projection, permission semantics and localisation identical across all three entry points, and means new tools are cheap — most are a permission check plus a `Send`.

### Why two features exist only for MCP

Delegating to the dashboard's queries is the default and holds for 41 of the 43 tools. Two responses were shaped for a canvas rather than a reader, and reusing them made the tool worse in a way no wording in the description could fix.

| Tool | Dashboard query | MCP query | Problem with reuse |
|------|-----------------|-----------|--------------------|
| `get_workflow_run` | `GetWorkflowRunDetailQuery` | `GetWorkflowRunAnalysisQuery` | Three parallel collections cross-referenced by GUID, plus `PositionX`/`PositionY`. `WorkflowStepRunDto.DependsOnStepIds` is never populated, so dependencies are only recoverable by joining `Edges` by id. |
| `list_reports` | `GetMetricReportListQuery` | `GetMetricReportSummaryListQuery` | Carries the full jsonb `Data` for every row. A page of twenty is hundreds of kilobytes of series data, discarded whenever the caller only wanted to know which reports exist. |

`GetWorkflowRunAnalysisQuery` resolves the graph before returning it: steps come back in execution order, `dependsOn` and `blocks` hold step **names**, layout coordinates are dropped, and `failedSteps` / `skippedSteps` / `notReachedSteps` state the collapse directly. A step that never ran has a null `status` rather than `Pending` — conflating the two makes a halted run look like it is still going.

`GetMetricReportSummaryListQuery` returns metadata plus `dataSizeBytes` and `ageMinutes`. Age matters more than it looks: the reporter worker runs on a schedule, so the newest report of a type is routinely hours old, and a caller given only `generatedAt` has to know the current time to notice.

Both are ordinary features under `Milvaion.Application/Features` — nothing about them is MCP-specific beyond who currently calls them, and neither is wired to a controller. The REST endpoints still use the original queries.

### Why `get_report` parses the payload

`MetricReportDetailDto.Data` is a `string` over a jsonb column, so serializing the DTO produces a JSON string containing escaped JSON. `MilvaionInsightTools.Unwrap` parses it into a `JsonElement` so it arrives as real nested JSON. This is a serialization concern rather than a data-access one, which is why it lives in the tool and not in a third feature. A payload that fails to parse is passed through unchanged and flagged with `dataIsRawString`.

---

## Testing

`/mcp` speaks JSON-RPC over HTTP, so it can be exercised without an MCP client.

```bash
# Expect 401
curl -i -X POST http://localhost:5000/mcp \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'

# Tool list
curl -X POST http://localhost:5000/mcp \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -H "X-ApiKey: $MILVAION_API_KEY" \
  -d '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'

# Tool call
curl -X POST http://localhost:5000/mcp \
  -H "Content-Type: application/json" \
  -H "Accept: application/json, text/event-stream" \
  -H "X-ApiKey: $MILVAION_API_KEY" \
  -d '{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"get_overview","arguments":{}}}'
```

Worth covering explicitly:

- A key **without** `ScheduledJobManagement.Trigger` calling `trigger_job` must fail. This is the guarantee the read-only key story rests on.
- A **revoked** key must stop working immediately, not after the cache expires.
- A key issued under an older `ApiKey.Version` must be rejected with the retired-secret message.

---

## Further Reading

- [MCP C# SDK](https://csharp.sdk.modelcontextprotocol.io/)
- [Model Context Protocol specification](https://modelcontextprotocol.io/specification/)
- [Architecture](ARCHITECTURE.md)
- [Development](DEVELOPMENT.md)
