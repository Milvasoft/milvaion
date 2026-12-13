---
id: introduction
title: Introduction
sidebar_position: 10
description: What Milvaion is, what teams build with it, when it fits and how it works.
---

<p align="center">
  <img src={require('./src/logo256.png').default} alt="Milvaion" />
</p>

# Introduction

Milvaion is a **self-hosted workflow platform with a distributed job engine underneath**. You build a workflow on a canvas, start it from a schedule, a webhook, a form, a chat, an HTTP endpoint or a new item in another app, and every step runs on a worker you host. The same engine runs plain scheduled jobs, so one installation covers both the automations your team clicks together and the background jobs your services depend on.

It is open source under the Apache License 2.0, with every feature free.

:::tip Already using Hangfire or Quartz.NET?

You do not have to migrate. Milvaion plugs into your existing scheduler in **two lines of code** and gives you a unified dashboard, execution history, metrics and alerting across every service, without touching your job code.

**→ [Hangfire & Quartz.NET Integration](./18-external-scheduler.md)**

:::

## What Teams Build With It

| You want | In Milvaion |
|----------|-------------|
| **Automations between apps** | A new Stripe payment or Jira issue starts a run that writes to Google Sheets and posts to Slack, Teams or WhatsApp ([Connectors](./39-connectors.md)) |
| **An API without writing a service** | A workflow served as an HTTP endpoint of your project, with a generated OpenAPI document ([Workflow Endpoints](./50-workflow-endpoints.md)) |
| **AI agents and chat assistants** | An Agent step that uses your jobs, workflows and MCP tools, with a [knowledge base](./48-knowledge-bases.md) and a memory, behind a chat page or a widget on your site ([Forms and Chat](./49-forms-and-chat.md)) |
| **Data pipelines** | Read a file or a database, transform the rows, load them elsewhere, on a schedule ([Workflows](./20-workflows.md)) |
| **Background jobs** | Cron jobs with retries, timeouts and dead-lettering, written in .NET, Node.js, Go, Python, Java, PHP, Rust or Ruby |

## What Problem Does Milvaion Solve?

Most automation tools run every step inside their own process, and most job schedulers run jobs inside the process that schedules them. That works until:

- A long-running step blocks the others
- A crashing step takes the whole system down
- A step needs different hardware (a GPU, more memory) or has to run inside a network the tool cannot reach
- You want to scale execution separately from the dashboard

Milvaion keeps **deciding what runs** apart from **running it**:

```
┌─────────────────────┐        ┌─────────────────┐       ┌─────────────────┐
│    Milvaion API     │        │ RabbitMQ/Kafka  │       │    Workers      │
│                     │──────▶│  or HTTP/gRPC   │──────▶│  (your hosts)   │
│ • Workflow engine   │        │                 │       │                 │
│ • Triggers & cron   │        │ • Job messages  │       │ • Built-in jobs │
│ • Dashboard & API   │        │ • Status        │       │ • Your own jobs │
│ • Apps, AI, files   │        │ • Log streams   │       │ • Any language  │
└─────────────────────┘        └─────────────────┘       └─────────────────┘
```

Every workflow step keeps its own input, output, logs and retries, so a failed step can be rerun without starting the workflow again.

## When Should You Use Milvaion?

### Good Fit ✅

| Scenario | Why Milvaion Works |
|----------|-------------------|
| **Self-hosted automation** | Workflows, app connections and secrets stay on your own servers |
| **Workflows that need real jobs** | Steps run as jobs on workers, with retry policies, timeouts and a dead letter queue |
| **Scheduled background jobs** | Cron with time zones, missed-run policies, priorities and exclusion calendars |
| **Long-running or heavy steps** | Workers are isolated from the API; route steps to GPU or high-memory workers |
| **Several teams on one installation** | [Projects](./41-projects.md) keep jobs, workflows, secrets and API keys apart |
| **Compliance and audit** | Full execution history with logs in PostgreSQL, and an audit trail |
| **Existing Hangfire/Quartz.NET estates** | [Integrate without migrating](./18-external-scheduler.md): monitor every scheduler in one dashboard |
| **Moving off n8n, Kestra or crontab** | [Import](./44-importing.md) jobs and workflows with a dry-run plan first |

### Not a Good Fit ❌

| Scenario | Better Alternative |
|----------|-------------------|
| **Simple in-process background tasks** | Use `BackgroundService` or Hangfire; you can still [add Milvaion monitoring](./18-external-scheduler.md) on top |
| **Real-time event streaming** | Use dedicated event streaming (Kafka, Azure Event Hubs); Milvaion can start a workflow from a queue message |
| **Sub-second scheduling** | Milvaion dispatches at one-second resolution at best |

A single server is fine: `deploy/compose/standalone.yml` runs only the API and PostgreSQL, and workers connect to the API over HTTP.

## Core Concepts

| Concept | What It Is |
|---------|-----------|
| **Workflow** | A graph of steps with triggers, run by the engine in the API |
| **Step** | One node of a workflow: a Task that runs a job, or a step the engine runs itself (Condition, Merge, Transform, Agent, …) |
| **Trigger** | What starts a workflow: cron, webhook, form, chat, endpoint, app event, mail, queue, file or another run |
| **Job** | A recurring or one-time execution definition, on its own or behind a Task step |
| **Worker** | A process that runs jobs; built-in or written with an SDK |
| **Occurrence / Execution** | One run of a job, with status, logs and duration |
| **Connection** | A signed-in app (Google, Meta, Slack, …) that workflows of the project can use |

## How It Works

1. A **trigger fires**: a cron time arrives, a form is sent, a request reaches an endpoint, an app has a new item.
2. The **workflow engine** starts a run and works out which steps can go.
3. Steps the engine runs itself (conditions, transforms, files, knowledge) complete inside the API.
4. **Task steps are dispatched** as jobs to a worker that can run them, over RabbitMQ, Kafka, HTTP or gRPC.
5. The **worker runs the job** and streams status and logs back.
6. The engine passes the step's result to the next steps through [expressions](./20-workflows.md#expressions), follows branches and applies retry policies.
7. Everything is stored in PostgreSQL and shown live in the dashboard.

A plain scheduled job follows steps 4 to 7.

## Key Features

### Workflows
- **Visual builder** with test runs of single steps, versions, and draft and publish
- **Control flow**: Condition, Switch, Merge, Delay, ForEach, SubWorkflow, WaitForEvent and Approval
- **Steps without a worker**: Transform (JSONata), File (CSV, Excel, JSON), key/value store, knowledge bases
- **Per-step retry policies** and an `error` port to handle a failure on its own path

### Apps and AI
- **[Connectors](./39-connectors.md)**: Gmail, Google Sheets, WhatsApp, Slack, Teams, Notion, Stripe, GitHub, Jira, Supabase and more, as steps and triggers
- **Agent steps** with Claude, OpenAI or Gemini, using your jobs, workflows and MCP tools
- **[Knowledge bases](./48-knowledge-bases.md)** searched by meaning, stored in Milvaion's own PostgreSQL
- **[AI worker](./35-ai-worker.md)**, [evaluations](./38-ai-evaluations.md) and an [assistant](./36-ai-assistant.md) in the dashboard
- **[MCP server](./25-mcp-server.md)**: connect Claude Code, Cursor or GitHub Copilot and ask about jobs and workflows

### Reliability
- **At-least-once delivery** via RabbitMQ publisher confirms and manual ACK, or Kafka offsets
- **Automatic retries** with exponential backoff, a **dead letter queue**, and **zombie detection**
- **Auto disable** for jobs that keep failing

### Scale and Operations
- **Horizontal worker scaling** and job-type routing
- **[Worker transports](./46-worker-transports.md)**: RabbitMQ, Kafka, HTTP or gRPC
- **[Files](./47-files.md)** between steps on local disk, S3-compatible storage or Azure Blob
- **[Secret references](./30-secret-references.md)** resolved from Vault, Azure Key Vault or configuration at dispatch

### Observability
- **Real-time dashboard** with live logs per execution and per step
- **Worker health monitoring** via heartbeats
- **OpenTelemetry** metrics and tracing
- **[Alerting](./19-alerting.md)** on failures over Google Chat, Microsoft Teams, Slack, email and in-app

### Developers and Teams
- **Simple `IAsyncJob` interface** with DI, auto-discovery and cancellation
- **[Workers in other languages](./26-other-language-workers.md)**: Node.js, Go, Python, Java, PHP, Rust and Ruby
- **[Jobs as code](./29-jobs-as-code.md)** with the `milvaion` CLI or Terraform
- **Role-based access**, SSO (OIDC, LDAP), [projects](./41-projects.md) and [API keys](./24-api-keys.md)

## Comparison with Alternatives

| Feature | Milvaion | n8n | Hangfire | Quartz.NET |
|---------|----------|-----|----------|------------|
| **Visual workflow builder** | ✅ | ✅ | ❌ | ❌ |
| **Where steps run** | Workers you host, any language | Inside n8n | Same process | Same process |
| **Retries, timeouts, dead letters per step** | ✅ | Retries only | Per job | Per job |
| **Cron with time zones and exclusion calendars** | ✅ | Time zones, no calendars | Time zones | ✅ |
| **Workflows as HTTP endpoints, forms, chat** | ✅ | ✅ | ❌ | ❌ |
| **AI agents and knowledge bases** | ✅ | ✅ | ❌ | ❌ |
| **MCP server for AI assistants** | ✅ | ✅ | ❌ | ❌ |
| **Monitors Hangfire and Quartz.NET** | ✅ | ❌ | N/A | N/A |
| **License** | Apache 2.0 | Sustainable Use | LGPL / commercial | Apache 2.0 |

:::note Not an either/or

Milvaion is not only a replacement: it also **monitors Hangfire and Quartz.NET** and **imports from n8n, Kestra and crontab**. Start with what you already run and move pieces over when it pays off.

:::

## Next Steps

- **[Quick Start](02-quick-start.md)** - Run Milvaion locally in a few minutes
- **[Workflows](20-workflows.md)** - Build your first workflow
- **[Connectors](39-connectors.md)** - Connect your apps
- **[Hangfire & Quartz.NET Integration](./18-external-scheduler.md)** - Already have a scheduler? Start here
- **[Your First Worker](04-your-first-worker.md)** - Run your own code as steps and jobs
