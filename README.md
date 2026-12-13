

<h1 align="center">Milvaion</h1>

<p align="center">
  <img src="./src/MilvaionUI/public/logo.png" alt="Milvaion logo" width="256" />
</p>

<p align="center">
<b>Self-hosted workflows and background jobs that run on your own workers.</b>
<br>
Open source (Apache 2.0) · any language · Docker in one command
<br>
<sub>Already on <b>Hangfire</b> or <b>Quartz.NET</b>? Keep it — <a href="#already-running-hangfire-or-quartznet">add Milvaion monitoring in two lines</a>.</sub>
</p>

<div align="center">

[![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?style=flat-square&logo=dotnet)](https://dotnet.microsoft.com/)
[![License: Apache 2.0](https://img.shields.io/badge/License-Apache%202.0-green?style=flat-square)](LICENSE)
[![NuGet Downloads](https://img.shields.io/nuget/dt/Milvasoft.Milvaion.Sdk.Worker?style=flat-square&label=downloads)](https://www.nuget.org/packages/Milvasoft.Milvaion.Sdk.Worker/)

[![CI](https://github.com/Milvasoft/milvaion/actions/workflows/ci.yml/badge.svg)](https://github.com/Milvasoft/milvaion/actions/workflows/ci.yml)
[![codecov](https://codecov.io/gh/Milvasoft/milvaion/branch/master/graph/badge.svg)](https://codecov.io/gh/Milvasoft/milvaion)
[![Release](https://github.com/Milvasoft/milvaion/actions/workflows/release.yml/badge.svg)](https://github.com/Milvasoft/milvaion/releases)
[![GitHub release](https://img.shields.io/github/v/release/Milvasoft/milvaion?include_prereleases&style=flat-square)](https://github.com/Milvasoft/milvaion/releases)


[🌐 Website](https://www.milvaion.com/) |
[📚 Documentation](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/milvaion-doc-guide) |
[🚀 Getting Started](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/quick-start) |
[📦 Packages](https://www.nuget.org/packages?q=Milvaion&includeComputedFrameworks=true&prerel=true) |
[🐳 Docker](https://hub.docker.com/r/milvasoft/milvaion-api)
</div>

<br>

<p align="center">
  <img src="./docs/src/workflow-builder.png" alt="A five-step workflow in the Milvaion builder: read a CSV file, wait, insert the rows into a database, join them and send a Google Chat message, with each step's status shown live" width="900" />
</p>

Drag steps onto a canvas, connect them and run. Every step runs on a worker you host, keeps its own input, output and logs, and can be retried on its own. Think of it as a self-hosted alternative to n8n for teams that also need a real job scheduler underneath: cron, retries, dead-lettering, timeouts and workers in .NET, Node.js, Go, Python, Java, PHP, Rust or Ruby.

### Try it in a minute

```bash
git clone https://github.com/Milvasoft/milvaion.git && cd milvaion
cp .env.example .env
docker compose up -d
```

Open **http://localhost:5000** and sign in as `rootuser` (see [Quick Start](#quick-start) for the password). A sample worker starts with the stack, so you can schedule a job or build a workflow right away.

## What is Milvaion?

Milvaion is a **self-hosted workflow platform with a distributed job engine underneath**. You build a workflow on a canvas, start it from a schedule, a webhook, a form, a chat, an HTTP endpoint or a new item in another app, and every step runs on a worker you host. The same engine runs plain scheduled jobs, so one installation covers both the automations your team clicks together and the background jobs your services depend on.

What teams build with it:

- **Automations between apps** - a new Stripe payment or Jira issue starts a run that writes to Google Sheets and posts to Slack, Teams or WhatsApp
- **APIs without a service** - serve a workflow as an HTTP endpoint of your project, with a generated OpenAPI document
- **AI agents and chat assistants** - an Agent step that uses your jobs, workflows and MCP tools, with a knowledge base and a conversation memory, behind a chat page or a widget on your site
- **Data pipelines** - read a file or a database, transform the rows, load them somewhere else, on a schedule
- **Background jobs** - cron jobs with retries, timeouts and dead-lettering, written in any of eight languages

```
┌─────────────────────┐        ┌─────────────────┐       ┌─────────────────┐
│    Milvaion API     │        │ RabbitMQ/Kafka  │       │    Workers      │
│                     │───────>│                 │──────>│  (your hosts)   │
│ • Workflow engine   │        │ • Job messages  │       │                 │
│ • Triggers & cron   │        │ • Status queues │       │ • Built-in jobs │
│ • Dashboard & API   │<───────│ • Log streams   │<──────│ • Your own jobs │
│ • Apps, AI, files   │        │                 │       │ • Any language  │
└─────────────────────┘        └─────────────────┘       └─────────────────┘
```

### Why Milvaion?

Most automation tools run every step inside their own process, and most job schedulers run jobs inside the process that schedules them. That works until a long step blocks the others, a crashing step takes the whole thing down, a step needs a GPU or a host inside your network, or you need to scale execution separately from the dashboard.

Milvaion keeps **deciding what runs** (the API and its workflow engine) apart from **running it** (workers). Workers connect over RabbitMQ, Kafka, HTTP or gRPC, run wherever your data is, and scale on their own. Every step keeps its own input, output, logs and retries, so a failed step can be rerun without starting the workflow again.

### Workers in any language

The scheduler is .NET, but workers don't have to be. Besides the .NET worker SDK, there are worker SDKs for **Node.js**, **Go**, **Python**, **Java**, **PHP**, **Rust** and **Ruby**. Workers written with them show up in the same dashboard, with live logs, retries, dead-lettering, cancellation, timeouts and graceful shutdown. Each worker carries a badge for its language.

![Workers in PHP, Go, Node.js, Python and .NET on the Workers page](./docs/src/workers-languages.png)

| Language | SDK |
|---|---|
| .NET | [`Milvasoft.Milvaion.Sdk.Worker`](./docs/githubdocs/WORKER-SDK.md) |
| Node.js | [`sdks/node/milvaion-worker`](./sdks/node/milvaion-worker/README.md) |
| Go | [`sdks/go/milvaion`](./sdks/go/milvaion/README.md) |
| Python | [`sdks/python/milvaion-worker`](./sdks/python/milvaion-worker/README.md) |
| Java / Kotlin | [`sdks/java/milvaion-worker`](./sdks/java/milvaion-worker/README.md) |
| PHP | [`sdks/php/milvaion-worker`](./sdks/php/milvaion-worker/README.md) |
| Rust | [`sdks/rust/milvaion-worker`](./sdks/rust/milvaion-worker/README.md) |
| Ruby | [`sdks/ruby/milvaion-worker`](./sdks/ruby/milvaion-worker/README.md) |

Any other language can join through the [worker protocol](./docs/githubdocs/WORKER-PROTOCOL.md), which documents the queues and message formats. To schedule existing scripts without an SDK, use the built-in **Command Worker**.

---

## Already Running Hangfire or Quartz.NET?

**You don't have to migrate to adopt Milvaion.**

Milvaion plugs into the scheduler you already run. Your scheduler keeps owning triggers, storage and cron expressions. Your job code doesn't change. Milvaion adds one real-time dashboard across every service, plus persisted execution history, metrics and alerting.

```csharp
// Hangfire - your existing setup stays exactly as it is
builder.Services.AddMilvaionHangfireIntegration(builder.Configuration);
builder.Services.AddHangfire((sp, config) => config.UseMilvaion(sp));

// Quartz.NET - your existing setup stays exactly as it is
builder.Services.AddMilvaionQuartzIntegration(builder.Configuration);
builder.Services.AddQuartz(q => q.UseMilvaion(builder.Services));
```

That's the whole integration.

### The problem this solves

A typical .NET estate ends up with background jobs scattered across a dozen services — each with its own dashboard behind its own URL and its own auth. Nobody can answer *"which jobs failed last night?"* without opening every one of them, and history vanishes when the retention window rolls over.

| Before | After |
|--------|-------|
| One dashboard per service | One dashboard for the whole estate |
| History limited by Hangfire/Quartz retention | Full execution history in PostgreSQL |
| Logs only in each app's own sink | Real-time log streaming per execution |
| Failures noticed when someone complains | Multi-channel alerts on failure and timeout |
| No cross-service metrics | Success rate, duration and EPM per job |

### The adoption path

1. **Add monitoring** — two lines per application. No migration window, no change to job code.
2. **Get visibility** — every Hangfire and Quartz.NET job appears in the dashboard, flagged as external.
3. **Migrate selectively, or never** — when one job outgrows in-process execution, move just that job to a Milvaion worker. Everything else keeps running untouched.

Plenty of teams stop at step 2. That's a perfectly good outcome.

| Scheduler | Package | Status |
|-----------|---------|--------|
| **Hangfire** | `Milvasoft.Milvaion.Sdk.Worker.Hangfire` | ✅ Available |
| **Quartz.NET** | `Milvasoft.Milvaion.Sdk.Worker.Quartz` | ✅ Available |

📖 **[Full Integration Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/external-schedulers)**

---

## Features

![Job executions in the Milvaion dashboard](./docs/src/executions.png)

### Workflows
- **Visual builder** - drag steps onto a canvas, connect them, test a step on its own and publish a version
- **Control flow** - Condition, Switch, Merge, Delay, ForEach and SubWorkflow steps; wait for an event or for people to approve
- **Steps that need no worker** - transform data with JSONata, read and write CSV, Excel and JSON files, a key/value store and knowledge bases, inside the engine
- **Expressions** - `{{ steps.fetch.result.items[0].price }}` in any step's input, with a preview against the last run's data
- **Per-step retry policies** - attempts, fixed or exponential backoff and a timeout per step; an `error` port handles a failure on its own path
- **Versions and test runs** - draft and publish, compare versions, run a test without starting flow triggers

### Triggers
- **Schedules** - cron with time zones, or one run at a given time that can be moved or cancelled
- **Webhooks and app events** - a POST to a hook URL, a service webhook, or a new item found by polling an app
- **Forms and chat** - a public form page, a chat page or a chat widget on your own site starts a run ([Forms and Chat](./docs/portaldocs/49-forms-and-chat.md))
- **HTTP endpoints** - serve a workflow at `/api/v1/endpoints/{project}/{path}` with its own method, path parameters and OpenAPI document ([Workflow Endpoints](./docs/portaldocs/50-workflow-endpoints.md))
- **Mail, queues and files** - a mail in an IMAP folder, a message on a broker, a file on SFTP or S3
- **Other runs** - start when a job or another workflow ends in a chosen state

### Apps
Gmail, Google Calendar, Google Sheets, Google Chat, WhatsApp, Instagram, Discord, Slack, Teams, Telegram, Notion, Stripe, GitHub, Jira, Supabase, Cloud Firestore, Crewhall or any HTTP API, as workflow steps and triggers. Sign in with Google or Meta once and every workflow of the project can use the connection. A failed execution can open a Jira issue on its own. See [Connectors](./docs/portaldocs/39-connectors.md).

### AI
- **Agent steps** - a model (Claude, OpenAI or Gemini) that calls your jobs, workflows and MCP tools until it answers, with a conversation memory
- **Knowledge bases** - add documents and search them by meaning from workflows and agents; vectors are stored in Milvaion's own PostgreSQL
- **AI worker and evaluations** - send prompts as a job, and compare prompts and models on your own cases before you use them
- **Assistant in the dashboard** - ask about jobs, runs and logs; it acts with your permissions and changes nothing without your confirmation

### Jobs and scheduling
- **Simple `IJob` interfaces** - implement one method, with full DI, auto-discovery and cancellation
- **Per-job time zones** - cron expressions run at local wall clock time in any IANA zone, with predictable daylight saving behaviour
- **Missed-run policy** - run once (the default), skip, or catch up on every run missed while the API was down
- **Job priority** and **exclusion calendars** - skip holidays or maintenance days; skipped runs are recorded as skipped, not failed

See [Scheduling Options](docs/portaldocs/31-scheduling.md), [Time Zones](docs/portaldocs/32-time-zones.md) and [Exclusion Calendars](docs/portaldocs/33-exclusion-calendars.md).

### Reliability
- **At-least-once delivery** via RabbitMQ publisher confirms and manual ACK, or Kafka offsets committed only after a job's outcome is reported
- **Automatic retries** with exponential backoff, a **dead letter queue** after the last retry, and **zombie detection** for stuck jobs
- **Auto disable** for jobs that keep failing (configurable threshold)
- **RabbitMQ, Kafka, HTTP or gRPC** between the API and workers ([Worker Transports](./docs/portaldocs/46-worker-transports.md))

### Scale and teams
- **Horizontal worker scaling** and **job-type routing** to specialised workers
- **Projects** - several teams share one installation, each with its own jobs, workflows, secrets, connections and API keys
- **Files** - steps pass files to each other on local disk, S3-compatible storage or Azure Blob
- **Import** jobs and workflows from n8n, Kestra, crontab, Kubernetes CronJobs, Hangfire, Quartz.NET and Temporal ([Importing](./docs/portaldocs/44-importing.md))

### Observability
- **Real-time dashboard** with SignalR updates, live logs per execution and per step
- **Worker health monitoring** via heartbeats
- **Alerts** on failure and timeout over several channels
- **OpenTelemetry support** for metrics and tracing

### Built-in workers

Workers that run out of the box with no code to write:

| Worker | Runs |
|--------|------|
| **HTTP** | REST calls, app actions and web scraping |
| **SQL** and **NoSQL** | Queries on relational databases, MongoDB, Redis and search engines |
| **Email** | Mail over SMTP |
| **Messaging** | Messages to RabbitMQ, Kafka, SQS, Azure Service Bus and Pub/Sub |
| **Command**, **Script** and **SSH** | Allow-listed programs, scripts and remote commands, with their output streamed |
| **Container** | Containers and Kubernetes jobs, such as a headless browser for one run ([Browser Workflows](./docs/portaldocs/52-browser-workflows.md)) |
| **Storage** and **File Transfer** | Files in buckets; SFTP transfers, archives and PGP |
| **Cloud Jobs** | AWS Lambda, ECS, Glue and Athena, Azure, Google Cloud Run and Databricks jobs |
| **AI** | Prompts to Claude, OpenAI or Gemini |
| **Reporter** | Reports from execution data |
| **Maintenance** | Milvaion's own data cleanup and archival |

### Secret References
Keep credentials out of job data. Write `{{secret:smtp-password}}` in a job's JSON data, a workflow step or a manual trigger, and Milvaion resolves it just before publishing the job to RabbitMQ. The database, API responses, the dashboard and the MCP tools only ever see the reference; the dashboard shows it with a lock icon. Values come from environment variables, configuration, **HashiCorp Vault** (KV v2) or **Azure Key Vault**, or your own `ISecretProvider`. A missing secret fails the occurrence with a clear message and nothing is published.

```json
{ "smtpPassword": "{{secret:smtp-password}}", "auth": "Bearer {{secret:vault:apps/billing#token}}" }
```

📖 **[Secret references guide →](./docs/portaldocs/30-secret-references.md)**

### External Scheduler Integration
Milvaion also monitors jobs running in **Quartz.NET** and **Hangfire** without replacing them — see [Already Running Hangfire or Quartz.NET?](#already-running-hangfire-or-quartznet) above.

### Single Sign-On (SSO)
Beyond local username/password login, Milvaion can federate authentication to an external identity provider:

- **OIDC (OpenID Connect)** — browser redirect SSO with providers such as Keycloak, Entra ID or Auth0.
- **LDAP / Active Directory** — the standard login form, with the password verified by a directory bind.

Both providers are **off by default** and enabled under `MilvaionConfig:Authentication`. The identity provider owns identity and group membership, while Milvaion owns authorization, you assign the permission set of each mirrored role inside Milvaion.

```json
{
  "MilvaionConfig": {
    "Authentication": {
      "Oidc": { "Enabled": true, "Authority": "https://keycloak.example.com/realms/milvaion", "ClientId": "milvaion-spa" },
      "Ldap": { "Enabled": false, "Host": "ldap.example.com", "Port": 636, "UseSsl": true, "BaseDn": "dc=corp,dc=example,dc=com" }
    }
  }
}
```

📖 **[SSO setup guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/security)**

### MCP Server
Point Claude Code, Cursor or GitHub Copilot at Milvaion and ask about your jobs and workflows in plain language:

```json
{
  "mcpServers": {
    "milvaion": {
      "type": "http",
      "url": "https://milvaion.yourcompany.com/mcp",
      "headers": { "X-ApiKey": "your-api-key" }
    }
  }
}
```

> *"Which jobs failed last night and why?"*

More than forty tools — reading, triggering, pausing, editing and deleting — each gated by the same permissions used everywhere else. A read-only api key gives an assistant full visibility and no ability to change anything. The MCP server itself is only a data source: it never calls a language model.

📖 **[MCP Server Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/mcp-server)**

### Jobs as Code
Keep job definitions in Git and apply them from CI, with the `milvaion` CLI or the Terraform provider:

```yaml
# jobs.yaml
apiVersion: milvaion/v1
kind: Job
metadata:
  name: nightly-invoice-report
spec:
  worker: reporter-worker
  jobName: InvoiceReportJob
  cron: "0 0 2 * * *"
  jobData: { format: pdf }
```

```bash
milvaion diff -f jobs.yaml            # what would change
milvaion apply -f jobs.yaml --prune   # create, update, and delete jobs removed from the file
milvaion trigger nightly-invoice-report --follow
```

```hcl
resource "milvaion_job" "invoice_report" {
  name            = "nightly-invoice-report"
  worker_id       = "reporter-worker"
  job_name        = "InvoiceReportJob"
  cron_expression = "0 0 2 * * *"
  job_data        = jsonencode({ format = "pdf" })
}
```

Both use an [api key](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/api-keys) and the regular REST API. CLI binaries for Linux, macOS and Windows are attached to the `cli-v*` releases.

📖 **[Jobs as Code Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/jobs-as-code)**

---

## Quick Start

### Prerequisites

- **Docker Desktop** (v20.10+) with Docker Compose
- **Web browser** for the dashboard

### 1. Start the Stack

```bash
# Clone the repository
git clone https://github.com/Milvasoft/milvaion.git
cd milvaion

# Create the local settings (passwords and signing keys)
cp .env.example .env

# Start all services
docker compose up -d
```

To run the stack on Kafka instead of RabbitMQ, add the Kafka Compose file:

```bash
docker compose -f docker-compose.yml -f docker-compose.kafka.yml up -d
```

### 2. Access the Dashboard

Open **http://localhost:5000** in your browser.

- Default username: `rootuser`
- Get password: `admin` (which is defined in docker-compose.yml) or if not defined auto generated password : `docker logs milvaion-api 2>&1 | grep -i "password"`

### 3. Build Your First Workflow

Open **Workflows → New workflow**, drag an **HTTP request** step onto the canvas, point it at any URL and press **Run**. The run opens with each step's status, input, output and logs. Add a **Condition** after it, connect two more steps to its `true` and `false` ports, and add a cron or webhook trigger when you want it to start on its own.

To schedule a plain job instead, call the API:

```bash
curl -X POST http://localhost:5000/api/v1/jobs/job \
  -H "Content-Type: application/json" \
  -d '{
    "displayName": "My First Job",
    "workerId": "sample-worker-01",
    "selectedJobName": "SampleJob",
    "cronExpression": "* * * * *",
    "isActive": true,
    "jobData": "{\"message\": \"Hello from Milvaion!\"}"
  }'
```

📖 **[Full Quick Start Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/quick-start)**

---

## Architecture

Milvaion is organized in onion-architecture layers, Domain at the center, then Application, then Infrastructure and the API on the outside:

![Architecture](./docs/portaldocs/src/architecture.png)

### Solution Structure

```
milvaion/
├── src/
│   ├── Core/
│   │   ├── Milvaion.Domain/          # Entities, enums, domain logic
│   │   └── Milvaion.Application/     # Use cases, DTOs, interfaces
│   ├── Infrastructure/
│   │   └── Milvaion.Infrastructure/  # EF Core, external services
│   ├── Presentation/
│   │   └── Milvaion.Api/             # REST API, controllers, dashboard
│   ├── Sdk/
│   │   ├── Milvasoft.Milvaion.Sdk/        # Client SDK
│   │   └── Milvasoft.Milvaion.Sdk.Worker/ # Worker SDK
│   ├── Workers/
│   │   ├── HttpWorker/               # Built-in HTTP worker
│   │   ├── SqlWorker/                # Built-in SQL worker
│   │   ├── EmailWorker/              # Built-in Email worker
│   │   ├── CommandWorker/            # Built-in Command worker
│   │   └── MilvaionMaintenanceWorker/ # Maintenance jobs
│   └── MilvaionUI/                   # React dashboard
├── sdks/
│   ├── node/milvaion-worker/         # Node.js worker SDK
│   ├── go/milvaion/                  # Go worker SDK
│   ├── python/milvaion-worker/       # Python worker SDK
│   ├── java/milvaion-worker/         # Java worker SDK
│   └── php/milvaion-worker/          # PHP worker SDK
├── tests/
│   ├── Milvaion.UnitTests/
│   └── Milvaion.IntegrationTests/
├── docs/
│   ├── portaldocs/                   # User documentation
│   └── githubdocs/                   # Developer documentation
└── build/                            # Build scripts
```

### Project Dependencies

![Project Dependencies](./docs/src/project-dependencies.png)

**Build Order:** Domain → Application → Infrastructure → Api → Tests

---

## Development Setup

### Prerequisites

- **.NET 11 SDK**
- **PostgreSQL 16**
- **Redis 7**
- **RabbitMQ 3.x**
- **Node.js 18+** (for UI development)

### Local Development

```bash
# Clone repository
git clone https://github.com/Milvasoft/milvaion.git
cd milvaion

# Start infrastructure (PostgreSQL, Redis, RabbitMQ)
docker compose up -d

```

### Running Tests

```bash
# Unit tests
dotnet test tests/Milvaion.UnitTests

# Integration tests (requires infrastructure)
dotnet test tests/Milvaion.IntegrationTests

# All tests with coverage
dotnet test --collect:"XPlat Code Coverage"
```

---

## Creating a Worker

### 1. Install the Template

```bash
dotnet new install Milvasoft.Templates.Milvaion
```

### 2. Create a New Worker

```bash
dotnet new milvaion-console-worker -n MyCompany.MyWorker
cd MyCompany.MyWorker
```

### 3. Implement a Job

```csharp
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;

public class MyCustomJob : IAsyncJob
{
    private readonly IMyService _myService;
    
    public MyCustomJob(IMyService myService)
    {
        _myService = myService;
    }
    
    public async Task ExecuteAsync(IJobContext context)
    {
        context.LogInformation("Starting my custom job...");
        
        var data = JsonSerializer.Deserialize<MyJobData>(context.Job.JobData);
        
        await _myService.ProcessAsync(data, context.CancellationToken);
        
        context.LogInformation("Job completed successfully!");
    }
}
```

📖 **[Full Worker Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/your-first-worker)**

---

## Workflows

A workflow is a **directed acyclic graph** of steps. The engine works out the order, passes data between steps, follows branches and handles failures; each step that does work runs as a job on a worker.

### Steps

| Step | What it does |
|------|--------------|
| **Task** | Runs a job on a worker: a built-in one, an app action or your own code |
| **Condition** / **Switch** | Routes the run through `true`/`false`, or through the first matching case |
| **Merge** | Waits for all, any, or a number of incoming branches |
| **Delay** / **WaitForEvent** / **Approval** | Waits for a time, an event sent to the API, or people to approve, without holding a worker |
| **SubWorkflow** / **ForEach** | Runs another workflow, once or for every item of a list |
| **Agent** | An AI model that uses jobs, workflows and MCP tools until it answers |
| **Transform** / **File** / **KV** / **Knowledge** | Reshapes data, reads or writes files, uses the key/value store or a knowledge base, inside the engine |

### Example: Conditional Pipeline

```
┌───────────┐      ┌───────────┐      ┌─────────────┐
│  Extract  │────► │ Price > 50│──T──►│ Send Invoice│
│  Prices   │      │(Condition)│      └─────────────┘
└───────────┘      └────┬──────┘
                        │ F
                  ┌─────▼─────┐
                  │  Log Skip │
                  └───────────┘
```

### Expressions

Every step has a key, and later steps read earlier results through it. A step's input is JSON whose texts may hold expressions:

```json
{
  "amount": "{{ steps.extract_prices.result.price }}",
  "title": "Invoice for {{ steps.extract_prices.result.item.name }}",
  "smtpPassword": "{{secret:smtp-password}}"
}
```

The condition in the example above is one expression. In the builder you can also put it together from rules (field, comparison, value) and preview it against the last run:

```json
{ "expression": "{{ steps.extract_prices.result.price > 50 && steps.extract_prices.status == 'Completed' }}" }
```

Expressions support paths and filters (`items[?(item.price > 10)]`), arithmetic, `??` and `? :`, and functions for text, lists, dates and JSON.

### Failure Handling

| Strategy | Behavior |
|----------|----------|
| **Stop on First Failure** | The run stops; running steps are cancelled and pending steps are skipped |
| **Continue on Failure** | Independent branches keep running; only steps that depend on the failed one are skipped |

A Task step can have its own **retry policy** (attempts, fixed or exponential backoff, a timeout per attempt), and an edge from its `error` port handles its failure on a separate path. A step whose job throws a **retry-after** error (for example "the API quota resets at 11:00") waits until that time and is rerun without using up its retries.

📖 **[Full Workflows Guide →](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/workflows)**

---

## Documentation

### User Documentation (Portal Docs)

| Document | Description |
|----------|-------------|
| [Introduction](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/introduction) | What Milvaion is and when to use it |
| [Hangfire & Quartz.NET Integration](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/external-schedulers) | Keep your existing scheduler, add Milvaion monitoring |
| [Api Keys](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/api-keys) | Credentials for CI pipelines, scripts and MCP clients |
| [MCP Server](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/mcp-server) | Connect Claude Code, Cursor or Copilot to Milvaion |
| [Jobs as Code](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/jobs-as-code) | Manage jobs from Git with the `milvaion` CLI or Terraform |
| [Quick Start](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/quick-start) | Get running in under 10 minutes |
| [Core Concepts](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/core-concepts) | Architecture and key terms |
| [Your First Worker](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/your-first-worker) | Create a custom worker |
| [Implementing Jobs](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/implementing-jobs) | Advanced job patterns |
| [Configuration](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/configuration) | All configuration options |
| [Deployment](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/deployment) | Docker and Kubernetes deployment |
| [Kubernetes (Helm)](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/kubernetes-helm) | Install with the Helm chart |
| [Reliability](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/reliability) | Retry, DLQ, zombie detection |
| [Scaling](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/scaling) | Horizontal scaling strategies |
| [Monitoring](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/monitoring) | Health checks, metrics, logging |
| [Workflows](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/workflows) | Steps, triggers, expressions, retries and versions |
| [Connectors](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/connectors) | Apps as workflow steps and triggers |
| [Forms and Chat](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/forms-and-chat) | Start workflows from a public form, a chat page or a widget |
| [Workflow Endpoints](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/workflow-endpoints) | Serve a workflow as an HTTP endpoint |
| [Knowledge Bases](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/knowledge-bases) | Documents that workflows and agents search by meaning |
| [AI Worker](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/ai-worker) | Prompts to Claude, OpenAI or Gemini as jobs and steps |
| [AI Assistant](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/ai-assistant) | Ask about jobs, runs and logs in the dashboard |
| [Files](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/files) | Files between steps on disk, S3 or Azure Blob |
| [Projects](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/projects) | Several teams on one installation |
| [Importing](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/importing) | Move from n8n, Kestra, crontab, Hangfire, Quartz.NET and Temporal |
| [Worker Gateway](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/worker-gateway) | Connect workers over HTTP without a broker |
| [Using Kafka](./docs/portaldocs/34-using-kafka.md) | Run Milvaion on Apache Kafka instead of RabbitMQ |

### Developer Documentation (GitHub Docs)

| Document | Description |
|----------|-------------|
| [Contributing](./CONTRIBUTING.md) | How to contribute |
| [Architecture](./docs/githubdocs/ARCHITECTURE.md) | Technical architecture deep-dive |
| [Development](./docs/githubdocs/DEVELOPMENT.md) | Development environment setup |
| [Worker SDK](./docs/githubdocs/WORKER-SDK.md) | Worker SDK reference |
| [Worker Protocol](./docs/githubdocs/WORKER-PROTOCOL.md) | Language-neutral protocol for writing workers in any language |
| [Kafka Transport](./docs/githubdocs/KAFKA-TRANSPORT.md) | Design and wire format of the optional Kafka transport |
| [Node.js Worker SDK](./sdks/node/milvaion-worker/README.md) | Running Milvaion jobs in Node.js |
| [Go Worker SDK](./sdks/go/milvaion/README.md) | Running Milvaion jobs in Go |
| [Python Worker SDK](./sdks/python/milvaion-worker/README.md) | Running Milvaion jobs in Python |
| [Java Worker SDK](./sdks/java/milvaion-worker/README.md) | Running Milvaion jobs on the JVM |
| [PHP Worker SDK](./sdks/php/milvaion-worker/README.md) | Running Milvaion jobs in PHP |
| [Rust Worker SDK](./sdks/rust/milvaion-worker/README.md) | Running Milvaion jobs in Rust |
| [Ruby Worker SDK](./sdks/ruby/milvaion-worker/README.md) | Running Milvaion jobs in Ruby |
| [MCP Server](./docs/githubdocs/MCP-SERVER.md) | MCP server and api key auth internals |
| [milvaion CLI](./tools/milvaion-cli/README.md) | CLI internals, the YAML schema table, releasing |
| [Terraform Provider](./tools/terraform-provider-milvaion/README.md) | Provider development, acceptance tests, GPG and registry setup |
| [Security](./SECURITY.md) | Security policies |

---

## Tech Stack

| Component | Technology |
|-----------|------------|
| **Backend** | .NET 11, ASP.NET Core |
| **Database** | PostgreSQL 16, Entity Framework Core |
| **Cache/Scheduling** | Redis 7 |
| **Message Queue** | RabbitMQ 3.x, or Apache Kafka 3.x |
| **Frontend** | React, TypeScript, Vite |
| **Real-time** | SignalR |
| **Logging** | Serilog, Seq |
| **Metrics** | OpenTelemetry, Prometheus |
| **Testing** | xUnit, FluentAssertions, Testcontainers |
| **CI/CD** | GitHub Actions, Docker |

### Key Libraries

- **CQRS**: MediatR, Milvasoft.Components.CQRS
- **Data Access**: Npgsql.EntityFrameworkCore.PostgreSQL, Milvasoft.DataAccess.EfCore
- **Authentication**: JWT Bearer, Milvasoft.Identity
- **API**: Asp.Versioning.Mvc, Scalar (OpenAPI)
- **Validation**: FluentValidation
- **Messaging**: RabbitMQ.Client

---

## Contributing

We welcome contributions! Please see our [Contributing Guide](./CONTRIBUTING.md) for details.

### Quick Contribution Steps

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/amazing-feature`)
3. Make your changes
4. Run tests (`dotnet test`)
5. Commit your changes (`git commit -m 'feat: Add amazing feature.'`)
6. Push to the branch (`git push origin feature/amazing-feature`)
7. Open a Pull Request

Please read our [Code of Conduct](./CODE_OF_CONDUCT.md) before contributing.

---

## Packages

### NuGet Packages

| Package | Description | NuGet |
|---------|-------------|-------|
| `Milvasoft.Milvaion.Sdk` | Core SDK with domain models and shared types | [![NuGet](https://img.shields.io/nuget/v/Milvasoft.Milvaion.Sdk)](https://www.nuget.org/packages/Milvasoft.Milvaion.Sdk/) |
| `Milvasoft.Milvaion.Sdk.Worker` | Worker SDK for building job executors | [![NuGet](https://img.shields.io/nuget/v/Milvasoft.Milvaion.Sdk.Worker)](https://www.nuget.org/packages/Milvasoft.Milvaion.Sdk.Worker/) |
| `Milvasoft.Templates.Milvaion` | Project templates for creating workers | [![NuGet](https://img.shields.io/nuget/v/Milvasoft.Templates.Milvaion)](https://www.nuget.org/packages/Milvasoft.Templates.Milvaion/) |

### Installation

```bash
# Core SDK (for shared types)
dotnet add package Milvasoft.Milvaion.Sdk

# Worker SDK (for building workers)
dotnet add package Milvasoft.Milvaion.Sdk.Worker

# Worker Templates
dotnet new install Milvasoft.Templates.Milvaion
```

### Other Languages

These SDKs speak the same [worker protocol](./docs/githubdocs/WORKER-PROTOCOL.md) as the .NET SDK.

```bash
# Node.js
npm install @milvasoft/milvaion-worker

# Go
go get github.com/Milvasoft/milvaion/sdks/go/milvaion

# Python
pip install milvaion-worker

# Java / Kotlin (Maven Central): com.milvasoft:milvaion-worker:1.2.0

# PHP
composer require milvasoft/milvaion-worker

# Rust
cargo add milvaion-worker

# Ruby
gem install milvaion-worker
```

---

## Docker

### Docker Images

| Image | Description | Docker Hub |
|-------|-------------|------------|
| `milvasoft/milvaion-api` | API with the workflow engine, scheduler and dashboard | [![Docker](https://img.shields.io/docker/v/milvasoft/milvaion-api?label=docker)](https://hub.docker.com/r/milvasoft/milvaion-api) |
| `milvasoft/milvaion-<name>worker` | Built-in workers (http, sql, email, ai, …), one image each | [Docker Hub](https://hub.docker.com/u/milvasoft) |

### Quick Start with Docker

```bash
# Pull the latest image
docker pull milvasoft/milvaion-api:latest

# Run with Docker Compose, from the repository root
docker compose up -d
```

### Available at

- **API**: http://localhost:5000
- **Dashboard**: http://localhost:5000
- **Grafana**: http://localhost:3001 (admin/admin)
- **Prometheus**: http://localhost:9090
- **RabbitMQ Management**: http://localhost:15672 (guest/guest)
- **Seq Logs**: http://localhost:5341

---

## Kubernetes

The Helm chart in [`deploy/helm/milvaion`](deploy/helm/milvaion) installs the API and dashboard, the built-in
workers, an optional Ingress with TLS, and, for evaluation, single-pod PostgreSQL, RabbitMQ and Redis:

```bash
helm install milvaion oci://ghcr.io/milvasoft/charts/milvaion \
  --namespace milvaion --create-namespace \
  --set postgresql.enabled=true --set rabbitmq.enabled=true --set redis.enabled=true
```

For production, point it at your own PostgreSQL, RabbitMQ and Redis. See the
[chart README](deploy/helm/milvaion/README.md) and the
[Kubernetes guide](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/kubernetes-helm).

---

## License

Milvaion is licensed under the [Apache License 2.0](LICENSE), worker SDKs included.

Releases 2.0.0 to 2.8.0 were published under FSL-1.1-ALv2; Milvasoft makes them available under the Apache License 2.0 as well. Versions before 2.0 keep the license they were published under.

---

## Support

- 📖 [Documentation](https://portal.milvasoft.com/docs/1.0.1/open-source-libs/milvaion/milvaion-doc-guide)
- 🐛 [Issue Tracker](https://github.com/Milvasoft/milvaion/issues)
- 💬 [Discussions](https://github.com/Milvasoft/milvaion/discussions)

---

<a href="https://www.opensourcealternatives.to"><img src="https://www.opensourcealternatives.to/badge-osa.svg" alt="As seen on Open Source Alternatives"></a>

<p align="center">
  Built and maintained by <a href="https://github.com/Milvasoft">Milvasoft</a>.
</p>
