<p align="center">
  <img src="./docs/images/fulow-logo.png" alt="Fulow logo" width="320" />
</p>

<h1 align="center">Fulow</h1>

<p align="center">
  <b>Self-hosted workflow automation with a real job scheduler underneath.</b><br>
  Build workflows on a canvas, run every step on workers you host, in any language.<br>
  Open source under Apache 2.0. Every feature is free, including SSO, projects and AI.
</p>

<p align="center">
  <a href="https://github.com/Milvasoft/fulow/releases"><img src="https://img.shields.io/github/v/release/Milvasoft/fulow?style=flat-square" alt="Release"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache%202.0-green?style=flat-square" alt="License: Apache 2.0"></a>
  <a href="https://hub.docker.com/r/milvasoft/fulow-api"><img src="https://img.shields.io/docker/pulls/milvasoft/fulow-api?style=flat-square" alt="Docker pulls"></a>
  <a href="https://github.com/Milvasoft/fulow/actions/workflows/ci.yml"><img src="https://github.com/Milvasoft/fulow/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/Milvasoft/fulow/stargazers"><img src="https://img.shields.io/github/stars/Milvasoft/fulow?style=flat-square" alt="Stars"></a>
</p>

<p align="center">
  <a href="https://www.opensourcealternatives.to"><img src="https://www.opensourcealternatives.to/badge-osa.svg" alt="As seen on Open Source Alternatives"></a>
</p>

<p align="center">
  <a href="https://www.fulow.dev/">Website</a> ·
  <a href="https://portal.milvasoft.com/docs/fulow/2.0/introduction">Documentation</a> ·
  <a href="https://portal.milvasoft.com/docs/fulow/2.0/quick-start">Quick start</a> ·
  <a href="https://github.com/Milvasoft/fulow/discussions">Discussions</a>
</p>

<p align="center">
  <img src="./docs/src/ai-workflow.webp" alt="Asking the Fulow assistant for a workflow in plain words: it builds the steps on the canvas, and the first run finishes live in the editor" width="900" />
</p>

## Run it in two minutes

You need Docker. One file starts PostgreSQL, the API and six ready-made workers (HTTP, SQL, email, AI, reports, maintenance) from prebuilt images:

```bash
curl -O https://raw.githubusercontent.com/Milvasoft/fulow/master/deploy/compose/all-in-one.yml
docker compose -f all-in-one.yml up -d
docker compose -f all-in-one.yml logs api | grep "setup token"
```

Open **http://localhost:5000**, enter the token and choose a password for `rootuser`. Then open **Workflows → Start from a template** and run your first workflow. Every secret is generated on the first start; there is no default password.

- **Smallest setup:** [`standalone.yml`](deploy/compose/standalone.yml) runs only PostgreSQL, file storage and the API. Workers connect over HTTP.
- **Kubernetes:** use the [Helm chart](#kubernetes).
- **From source:** `git clone https://github.com/Milvasoft/fulow.git && cd fulow && cp .env.example .env && docker compose up -d` builds the API and a sample worker.

## Why Fulow

Automation tools like n8n run every step inside their own process. Job schedulers like Hangfire run jobs inside the app that schedules them. Both work until a long step blocks the rest, a crash takes everything down, or a step has to run next to your data, behind your firewall or on a GPU.

Fulow keeps **deciding what runs** (the API and its workflow engine) apart from **running it** (workers). That gives you:

- **Workflows anyone can build, on infrastructure you control.** A visual builder, app connectors, forms and chat pages, with every step running on your own machines.
- **A scheduler you can trust in production.** Time zones, holiday calendars, missed-run policies, retries with backoff, dead-lettering, timeouts and auto-disable for jobs that keep failing.
- **Workers in any language.** SDKs for .NET, Node.js, Go, Python, Java, PHP, Rust and Ruby, or ready-made workers that need no code at all.
- **No paywall.** SSO (OIDC, LDAP), projects for several teams, secret references to Vault and Azure Key Vault, OpenTelemetry, the MCP server and AI steps are all in the open-source build.

## What you can build

- **App automations.** A Stripe payment or a new Jira issue starts a run that writes to Google Sheets and posts to Slack, Teams or WhatsApp.
- **APIs without writing a service.** Serve a workflow as an HTTP endpoint with a generated OpenAPI document.
- **AI agents and chat assistants.** An Agent step uses your jobs, workflows and MCP tools, with a knowledge base and memory, behind a chat page or a widget on your site.
- **Data pipelines.** Read a file or a database, transform the rows with JSONata, load them somewhere else on a schedule.
- **Background jobs.** Cron jobs with retries and dead-lettering, written in any of eight languages, all in one dashboard.

## Features

**Workflows**
- Visual builder with Condition, Switch, Merge, Delay, ForEach, SubWorkflow, approval and wait-for-event steps
- Expressions such as `{{ steps.fetch.result.items[0].price }}`, previewed against the last run
- Per-step retries, timeouts and an `error` path; rerun one failed step without starting over
- Drafts, versions, diffs and test runs; built-in steps for transforms, files, a key/value store and knowledge bases

**Triggers**
- Cron with time zones, one-off scheduled runs, webhooks with presets for Stripe, GitHub, Meta and Jira
- Public forms, chat pages, embeddable chat widgets and HTTP endpoints
- IMAP mail; RabbitMQ, Kafka, SQS and Azure Service Bus messages; files on SFTP or S3; new items polled from apps
- The end of another job or workflow

**Apps and built-in workers**
- Gmail, Google Calendar, Google Sheets, Google Drive, Google Chat, Slack, Teams, Discord, Telegram, WhatsApp, Instagram, Notion, Stripe, GitHub, GitLab, Azure DevOps, Jira, Todoist, YouTube, Supabase, Cloud Firestore and any HTTP API
- Ready-made workers: HTTP and web scraping, SQL and NoSQL, email, messaging, command, script and SSH, containers and Kubernetes jobs, storage and SFTP with PGP, cloud jobs (AWS, Azure, Google Cloud, Databricks), AI and reports

**AI**
- Agent steps with Claude, OpenAI or Gemini, using your own API keys
- Knowledge bases stored in Fulow's own PostgreSQL, plus prompt and model evaluations
- An assistant in the dashboard that drafts jobs and workflows and changes nothing without your confirmation
- An [MCP server](https://portal.milvasoft.com/docs/fulow/2.0/mcp-server) so Claude Code, Cursor or Copilot can run and inspect your jobs and workflows

**Operations**
- Real-time dashboard with live logs per run and per step, worker heartbeats and alerts on failure or timeout
- At-least-once delivery over RabbitMQ, Kafka, HTTP or gRPC; zombie detection and auto-disable
- Projects, API keys, SSO, secret references, Git sync, a CLI and a Terraform provider for jobs and workflows as code
- Import from n8n, Kestra, Temporal, crontab, Kubernetes CronJobs, Hangfire and Quartz.NET

## How it works

```
 Triggers                    Fulow API                     Your workers
 cron · webhooks    ──▶   workflow engine     ── RabbitMQ ──▶  built-in workers
 forms · chat             scheduler · retries     Kafka        .NET · Node · Go
 queues · files     ◀──   dashboard · MCP     ◀─ HTTP/gRPC ──  Python · Java · …
                          PostgreSQL
```

Every step is a message to a worker. The worker reports its status and streams logs back, and the API decides what runs next. Workers scale on their own and run anywhere that can reach the broker or the API.

## Write a worker in your language

```csharp
public class SendInvoice : IAsyncJob
{
    public async Task ExecuteAsync(IJobContext context)
    {
        var invoice = JsonSerializer.Deserialize<Invoice>(context.Job.JobData);
        context.LogInformation($"Sending invoice {invoice.Id}");
        // your code
    }
}
```

| Language | SDK |
|---|---|
| .NET | [`Milvasoft.Fulow.Sdk.Worker`](./docs/githubdocs/WORKER-SDK.md) |
| Node.js | [`sdks/node/fulow-worker`](./sdks/node/fulow-worker/README.md) |
| Go | [`sdks/go/fulow`](./sdks/go/fulow/README.md) |
| Python | [`sdks/python/fulow-worker`](./sdks/python/fulow-worker/README.md) |
| Java / Kotlin | [`sdks/java/fulow-worker`](./sdks/java/fulow-worker/README.md) |
| PHP | [`sdks/php/fulow-worker`](./sdks/php/fulow-worker/README.md) |
| Rust | [`sdks/rust/fulow-worker`](./sdks/rust/fulow-worker/README.md) |
| Ruby | [`sdks/ruby/fulow-worker`](./sdks/ruby/fulow-worker/README.md) |

Any other language can use the [worker protocol](./docs/githubdocs/WORKER-PROTOCOL.md). To schedule existing scripts with no SDK, use the built-in command worker.

![Workers in .NET, Python, Go, PHP, Node.js and Java on the Workers page](./docs/src/workers-languages.png)

## How Fulow compares

| | Fulow | n8n | Windmill | Temporal | Hatchet |
|---|---|---|---|---|---|
| License | Apache 2.0 | Sustainable Use + paid features | AGPLv3 + paid features | MIT | MIT |
| Workflows are made in | Canvas, YAML or code | Canvas | Canvas, YAML or scripts | Code | Code |
| Languages for your own steps | .NET, Node.js, Go, Python, Java, PHP, Rust, Ruby | JavaScript, Python | Many script languages | Go, Java, Python, TypeScript, .NET, Ruby, PHP, Rust | Python, TypeScript, Go, Ruby |
| Resumes after a crash | ✅ | Partly | Partly | ✅ | ✅ |
| Built-in AI agent step | ✅ | ✅ | ✅ | ❌ | ❌ |
| SSO and LDAP in the free version | ✅ | ❌ | Partly | Partly | Partly |
| Prebuilt app integrations | About 25 | Hundreds | Many | ❌ | ❌ |
| Managed cloud | ❌ | ✅ | ✅ | ✅ | ✅ |

Choose n8n when you need an integration Fulow does not have yet, or a hosted service. Details: [vs n8n](https://www.fulow.dev/vs/n8n) · [vs Windmill](https://www.fulow.dev/vs/windmill) · [vs Temporal](https://www.fulow.dev/vs/temporal) · [vs Hatchet](https://www.fulow.dev/vs/hatchet) · [vs Hangfire](https://www.fulow.dev/vs/hangfire) · [vs Quartz.NET](https://www.fulow.dev/vs/quartz-net).

The [introduction](https://portal.milvasoft.com/docs/fulow/2.0/introduction) has the full comparison and says when Fulow is not the right fit.

## Already running Hangfire or Quartz.NET?

Keep it. Two lines give every Hangfire and Quartz.NET job one shared dashboard, full history in PostgreSQL, live logs and alerts, with no change to your job code:

```csharp
builder.Services.AddFulowHangfireIntegration(builder.Configuration);
builder.Services.AddHangfire((sp, config) => config.UseFulow(sp));

builder.Services.AddFulowQuartzIntegration(builder.Configuration);
builder.Services.AddQuartz(q => q.UseFulow(builder.Services));
```

Move a job to a Fulow worker only when it outgrows in-process execution. See [Hangfire and Quartz.NET integration](https://portal.milvasoft.com/docs/fulow/2.0/external-schedulers).

## Kubernetes

```bash
helm install fulow oci://ghcr.io/milvasoft/charts/fulow \
  --namespace fulow --create-namespace \
  --set postgresql.enabled=true --set rabbitmq.enabled=true --set redis.enabled=true
```

For production, point the chart at your own PostgreSQL, RabbitMQ and Redis. See the [chart README](deploy/helm/fulow/README.md) and the [Kubernetes guide](https://portal.milvasoft.com/docs/fulow/2.0/kubernetes-helm).

## Documentation

| Start here | Build | Run in production |
|---|---|---|
| [Introduction](https://portal.milvasoft.com/docs/fulow/2.0/introduction) | [Workflows](https://portal.milvasoft.com/docs/fulow/2.0/workflows) | [Deployment](https://portal.milvasoft.com/docs/fulow/2.0/deployment) |
| [Quick start](https://portal.milvasoft.com/docs/fulow/2.0/quick-start) | [Connectors](https://portal.milvasoft.com/docs/fulow/2.0/connectors) | [Reliability](https://portal.milvasoft.com/docs/fulow/2.0/reliability) |
| [Core concepts](https://portal.milvasoft.com/docs/fulow/2.0/core-concepts) | [Forms and chat](./docs/portaldocs/49-forms-and-chat.md) | [Scaling](https://portal.milvasoft.com/docs/fulow/2.0/scaling) |
| [Your first worker](https://portal.milvasoft.com/docs/fulow/2.0/your-first-worker) | [Workflow endpoints](./docs/portaldocs/50-workflow-endpoints.md) | [Monitoring](https://portal.milvasoft.com/docs/fulow/2.0/monitoring) |
| [Importing](./docs/portaldocs/44-importing.md) | [AI worker](https://portal.milvasoft.com/docs/fulow/2.0/ai-worker) | [Configuration](https://portal.milvasoft.com/docs/fulow/2.0/configuration) |
| [Jobs as code](https://portal.milvasoft.com/docs/fulow/2.0/jobs-as-code) | [Knowledge bases](./docs/portaldocs/48-knowledge-bases.md) | [Projects](https://portal.milvasoft.com/docs/fulow/2.0/projects) |

Developer docs (architecture, worker protocol, testing) are in [`docs/githubdocs`](./docs/githubdocs).

## Contributing

Issues, ideas and pull requests are welcome. Start with [CONTRIBUTING](./CONTRIBUTING.md), ask in [Discussions](https://github.com/Milvasoft/fulow/discussions), or report a bug in the [issue tracker](https://github.com/Milvasoft/fulow/issues).

If Fulow is useful to you, a ⭐ helps other people find it.

## License

[Apache License 2.0](LICENSE), worker SDKs included. Releases 2.0.0 to 2.8.0 were published under FSL-1.1-ALv2 and are also available under Apache 2.0.

<p align="center">
  <a href="https://www.opensourcealternatives.to"><img src="https://www.opensourcealternatives.to/badge-osa.svg" alt="As seen on Open Source Alternatives"></a><br>
  Built and maintained by <a href="https://github.com/Milvasoft">Milvasoft</a>.
</p>
