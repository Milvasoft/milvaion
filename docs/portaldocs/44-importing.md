---
id: importing
title: "Importing from Other Schedulers"
sidebar_label: "Importing"
sidebar_position: 134
description: "Move jobs and workflows to Fulow from n8n, Kestra, crontab, Kubernetes CronJobs, Hangfire, Quartz.NET and Temporal schedules: a dry-run plan, then an import that can be repeated without duplicates."
keywords: [migrate to fulow, n8n import, kestra import, crontab import, kubernetes cronjob migration, hangfire migration, quartz.net migration, temporal schedules]
---

# Importing from Other Schedulers

Fulow reads the exports of other schedulers and workflow tools and turns them into jobs and workflows of the current project:

| Source | What it reads | Becomes |
|--------|---------------|---------|
| **n8n** | Workflow JSON exports | Workflows |
| **Kestra** | Flow YAML | Workflows |
| **crontab** | A crontab file, user or system | Jobs |
| **Kubernetes CronJob** | CronJob manifests (YAML or `kubectl … -o json`) | Jobs |
| **Hangfire** | Recurring jobs from a storage export | Jobs, plus C# job stubs |
| **Quartz.NET** | `quartz_jobs.xml` or QRTZ_* table exports | Jobs, plus C# job stubs |
| **Temporal** | Schedules (`temporal schedule list/describe --output json`) | Jobs, plus C# job stubs |

## How It Works

1. **Plan.** The files are read and every job and workflow in them is mapped. Nothing is created. The plan lists each item as:
   - **Converted**: created as it is, switched on when the source had it on.
   - **Needs attention**: created **disabled**, with what to finish (a command to add to the Command worker, a secret to create, a node that could not be converted).
   - **Unsupported**: not created, with the reason.
2. **Choose.** Pick the items to create. A workflow that runs another workflow of the same import brings it along.
3. **Apply.** The plan is made again on the server with the current state of the project, and the chosen items are created in **one transaction**: either all of them or none.
4. **Report.** What was created, what is off and why, the secrets to create and the addresses of new webhook triggers (shown once).

Every created job and workflow is recorded with its source and its id in the source tool. **Importing the same files again does not create anything twice**: an unchanged item is skipped, a changed one is updated in place (same id, same step ids, a new version), and an item that someone changed in Fulow after the import is left as it is. Delete it to import it again.

Imported items carry the tag `imported:<source>`.

## Where to Import

- **Dashboard:** the **Import** button on the Jobs and Workflows pages, or **Settings → Tools → Import**. The wizard goes Source → Files (upload, drop or paste) → Plan → Choose → Report, and lists what was imported earlier.
- **CLI:** `fulow import <source> <file|dir>... [--dry-run]` (see [Jobs as Code](29-jobs-as-code.md#importing-from-other-schedulers)).
- **MCP:** `plan_import` and `apply_import` (see [MCP Server](25-mcp-server.md)).
- **API:** `POST /api/v1/imports/plan`, `POST /api/v1/imports/apply`, `POST /api/v1/imports/files`, `GET /api/v1/imports/items`.

### Permissions

| Permission | Allows |
|------------|--------|
| `ImportManagement.Plan` | Reading files and seeing the plan; downloading the generated files |
| `ImportManagement.Apply` | Creating the items. Also needs what creating them by hand needs: `ScheduledJobManagement.Create` (`.Update` for updates), `WorkflowManagement.Create` (`.Update`), and `WorkflowManagement.Trigger` for webhook triggers |
| `ImportManagement.List` | Seeing what earlier imports created |

The permissions are per project: an import creates its items in the project of the request, and the records of one project's imports are invisible in another.

## Credentials and Safety

Imported files are treated as untrusted:

- **Credentials never travel.** Passwords, tokens, API keys, `Authorization` headers, passwords in URLs and connection strings, n8n credentials, Kestra `secret('…')` and Kubernetes `secretKeyRef` become `{{secret:name}}` references. The plan and the report list the secrets to create, with where each was found, never the value. A job that refers to a secret the project does not have yet needs attention and is created disabled.
- **Nothing is run.** Expressions are translated or flagged, never evaluated; scripts and code nodes are not executed.
- **Safe parsing.** YAML anchors, aliases and tags are refused, XML DTDs and external entities are refused, JSON and YAML nesting is limited to 64 levels.
- **Limits.** At most 200 files and 5 MB together, 1000 items and 500 nodes or tasks per workflow.
- **Commands are listed, not run ad hoc.** A shell command becomes a job of the [Command worker](27-command-worker.md) that names a command; the definitions go into `commands.json`, which you add to the worker's configuration. A credential in a command line becomes a parameter filled from a secret, read as `$FULOW_PARAM_…`.

### Generated Files

The plan names the files it generates; download them from the Plan step, with `--files-out` or `POST /imports/files` (a zip):

| File | For |
|------|-----|
| `commands.json` | The `CommandWorker:Commands` entries of crontab, Kubernetes, Kestra shell and n8n Execute Command jobs |
| `sql-connections.json` | The `SqlExecutorConfig:Connections` of Kestra JDBC tasks, with `<password>` in place of the password |
| `stubs/*.cs`, `stubs/README.md` | A C# `IAsyncJob` class per Hangfire, Quartz.NET or Temporal job type, with a data class of its arguments |

## Workers

| Jobs | Go to | Default |
|------|-------|---------|
| HTTP requests (n8n HTTP Request, Kestra `http.Request`, `curl`/`wget`, connectors) | `HttpRequestSenderJob` | The registered HTTP worker |
| Shell commands | `CommandExecutionJob` | The registered Command worker |
| SQL (Kestra JDBC) | `SqlExecutionJob` | The registered SQL worker |
| Hangfire, Quartz.NET | The job type of the stub | `hangfire-worker`, `quartz-worker` |
| Temporal | The workflow type (`…Job`) | The schedule's task queue, or `temporal-worker` |

Each can be changed in the wizard (**Workers and time zone**), with CLI flags or with `options` in the API. A ported job is converted (and created switched on) only when its worker is already registered and offers the job type.

## Cron Conversion

Fulow cron has six fields, seconds first, and is evaluated by Cronos in the job's IANA time zone.

| Source | Conversion |
|--------|------------|
| Five fields (crontab, Kubernetes, n8n, Kestra) | `0` is put in front: `*/5 * * * *` → `0 */5 * * * *` |
| `@yearly`, `@annually`, `@monthly`, `@weekly`, `@daily`, `@midnight`, `@hourly` | Written out: `@daily` → `0 0 0 * * *` |
| `@every 90m` (Temporal) | As an interval (below) |
| `@reboot` | Unsupported: Fulow schedules by time |
| `CRON_TZ=…` / `TZ=…` prefix or line, Kubernetes `timeZone`, Kestra `timezone`, n8n workflow time zone | The job's time zone |
| A day of the month **and** a day of the week (crontab, Kubernetes, Temporal) | Needs attention: cron runs on days matching either, Fulow on days matching both. Split it into two jobs if both are meant |
| Quartz: `?` | `*` |
| Quartz days of the week 1–7 (Sunday = 1) | 0–6: `2-6` → `1-5`, `6#3` → `5#3`, `6L` → `5L`, `L` alone → `6`. Names stay |
| Quartz `L`, `L-n`, `W`, `LW`, `#` | Kept; Cronos understands them |
| A year field (Quartz, Hangfire, Temporal) | `*` is dropped; a real year needs attention and the job is created disabled |
| Six fields (Hangfire, Temporal, Kestra `withSeconds`) | Kept |
| Intervals (Quartz simple and calendar-interval triggers, Temporal intervals with phase, n8n intervals) | Exact when the interval divides a minute, an hour or a day (`1800s` with phase `300s` → `0 5/30 * * * *`); otherwise the nearest one that does, with a note |
| Windows time zone ids (Hangfire, Quartz) | Converted to IANA: `Turkey Standard Time` → `Europe/Istanbul`. An unknown zone runs in UTC and needs attention |

Daylight saving time follows Fulow's rules: a run inside the spring gap does not run that day, and a run in the repeated autumn hour runs once.

## Per Source

### n8n

Export with **Download** in the editor, `n8n export:workflow --all --output=…` or the API. One file may hold one workflow or a list.

| n8n | Fulow |
|-----|----------|
| Schedule Trigger, Cron, Interval | The workflow's cron. Only the first rule of the first schedule |
| Webhook | A webhook trigger with a new address (POST only). The path becomes its name |
| Manual Trigger | Nothing: workflows run on demand anyway |
| Execute Workflow Trigger | The input schema, from its input fields |
| Other triggers (app triggers, Form, Chat, Error) | Needs attention: have the other service call a webhook trigger |
| HTTP Request (v1–v4) | Task on the HTTP worker, result format `Body`. Method, URL, query, headers, JSON / form / raw body, timeout. Credentials become secret references; header and query auth credentials are sent as `Authorization` / `api_key` (check the name) |
| IF, Filter | Condition: `equals`, `notEquals`, `gt`, `lt`, `gte`, `lte`, `contains`, `startsWith`, `endsWith`, `isEmpty`, `exists`, `true`/`false`, length checks; `and`/`or`; case-insensitive strings |
| Switch (rules) | Switch with a port per output (renamed outputs keep their name); the fallback output becomes `default`. Expression mode: placeholder |
| Merge | Merge (`all`). Its item combining is not imported |
| Wait | Delay (time interval or a time), or WaitForEvent for webhook resumes (send the event instead) |
| Execute Workflow | SubWorkflow, when the workflow is in the import (it comes along) or was imported before; its mapped inputs become the step input |
| Loop Over Items (Split in Batches v3) | ForEach over a new workflow made of the loop body, one item at a time. Check the items expression |
| AI Agent | Agent node on an AI connection of the project (one of the model's provider if there is one), with the system message as instructions and the prompt as input. Tools and memory are not imported |
| Slack (post), Telegram (send), GitHub (create issue, comment), Jira (create issue, comment), Google Sheets (append), Microsoft Teams | Connector action on the HTTP worker, with a connection of that connector in the project (or one to create) |
| Execute Command | Command worker job (needs attention) |
| No Operation, disabled nodes | A Delay of 0 seconds |
| Edit Fields (Set) | Transform with a JSONata expression. References and text around them are converted; fields that use JavaScript are flagged |
| Code, Function | Task on the Script worker, JavaScript or Python, with `$input`, `$json`, `items` and `$('Node')` as in n8n. What it returns is `steps.<key>.result.outputs.data`. Helpers such as `this.helpers`, `$env` and `DateTime` are flagged |
| Stop and Error | Transform that fails with the message |
| AI Transform, other integration nodes | Placeholder (Delay of 0 seconds named `TODO: …`), needs attention |
| Sticky notes | Canvas notes |
| Node positions | Kept for the builder |
| Retry on fail, error output | Step policy, `error` edge |

**Expressions.** `{{ $json.x }}`, `$input.item.json`, `$('Node').item.json`, `$node["Node"].json`, `$now` and `$execution.id` are translated to `steps.<key>.result…`, `input…`, `now()` and `run.id`; a webhook's `$json.body.x` becomes `input.x`; `===` becomes `==`. Method calls and other JavaScript are flagged and the value is replaced by a readable `TODO n8n expression: …` text.

**Limits.** n8n runs a node once per item; a Fulow step runs once per run. Workflows that rely on item lists need a ForEach. Binary data, file bodies and pinned data are not imported.

### Kestra

One flow per YAML document; several documents may share a file.

| Kestra | Fulow |
|--------|----------|
| `namespace` + `id` | The workflow name; tags `namespace:…` and the labels |
| `inputs` | Input schema (STRING, INT, FLOAT, BOOLEAN, JSON, ARRAY, SELECT with `values`, defaults, required) |
| `variables` | Put in where expressions read them |
| Schedule trigger | The cron, time zone and inputs (schedule input). Conditions and backfill are noted |
| Webhook trigger | A webhook trigger with a new address; the Kestra key is not copied |
| Flow trigger, polling triggers | Needs attention |
| `core.http.Request` (and the older `fs.http.Request`) | HTTP task: uri, method, headers, body, form data, basic auth, timeout |
| `jdbc.<postgresql/sqlserver/mysql>.Query`/`Queries` | SQL worker task on a named connection (in `sql-connections.json`), NONE → NonQuery, FETCH/FETCH_ONE → Reader |
| `scripts.shell.Commands`/`Script`, `scripts.python/node` | Command worker task (in `commands.json`) |
| `Sequential`, `WorkingDirectory`, `AllowFailure` | Their tasks in order |
| `Parallel` | Parallel branches joined by a Merge |
| `If` | Condition with the `then` and `else` branches |
| `Switch` | Switch with a port per case and `default` |
| `ForEach`, `EachSequential`, `EachParallel` | ForEach over a new workflow of its tasks; `concurrencyLimit` is the concurrency; `taskrun.value` is `input.value` there |
| `Subflow` | SubWorkflow when the flow is in the import or was imported before |
| `Dag` | Its tasks with their `dependsOn` edges |
| `Sleep`, `Pause` with a delay | Delay; `Pause` without one waits for an event |
| `Log` | A Delay of 0 seconds |
| Slack/Teams `…IncomingWebhook` | HTTP POST to the webhook address, which becomes a secret |
| `retry`, `timeout` | Step policy |
| `errors`, `finally`, `afterExecution`, other plugins | Needs attention |

**Expressions.** `inputs.x`, `outputs.<task>.body` (HTTP), `.rows`/`.row`/`.size` (SQL), `.exitCode` (commands), `execution.id`, `vars.x`, `secret('X')`, and the filters `default`, `upper`, `lower`, `trim`, `length`, `json`, `first`, `last`, `keys`, `values`, `number` are translated. `jq`, `date`, Pebble tags and other functions are flagged.

### crontab

User crontabs (`crontab -l`) and system crontabs (`/etc/crontab`, `/etc/cron.d/*`, with a user after the schedule) are told apart by the file name and the entries; set **crontab format** to choose.

| crontab | Fulow |
|---------|----------|
| Schedule | Six part cron (see above) |
| `curl`/`wget` of one address, nothing else | HTTP job (method, headers, body, `-u` basic auth, `--max-time`, `-k`) |
| Any other command | Command worker job running `/bin/sh -c "<line>"`, needs attention until the command is in the worker's configuration |
| `CRON_TZ=` / `TZ=` | Time zone of the entries after it |
| Other `NAME=value` lines | The commands' environment; credentials become secret parameters |
| `MAILTO` | Not imported: the output is in the occurrence log; use alerts |
| `%` in a command | Needs attention |
| `@reboot` | Unsupported |

### Kubernetes CronJob

| CronJob | Fulow |
|---------|----------|
| `metadata.namespace/name` | Original id; tag `namespace:…` |
| `schedule`, `timeZone`, `CRON_TZ=` | Cron and time zone; without one the job runs in UTC |
| `concurrencyPolicy` | `Forbid` → Skip, `Allow` → Queue, `Replace` → Skip (needs attention) |
| `suspend: true` | Created disabled |
| `activeDeadlineSeconds` | Execution timeout |
| `startingDeadlineSeconds`, `backoffLimit` | Noted |
| Container `command` + `args` | A Command worker command; `sh -c` scripts as shell lines; a lone `curl`/`wget` as an HTTP job |
| `env` values, `secretKeyRef` | The command's environment; secrets and credentials as secret parameters |
| `configMapKeyRef`, `envFrom`, `fieldRef`, volumes, init containers, several containers | Needs attention |

The command runs on the Command worker's machine, not in the container image: build the worker's image with what the command needs.

### Hangfire

Recurring jobs are read from:

- the hash table of SQL Server (`[HangFire].[Hash]`) or Postgres (`hangfire.hash`), as CSV or JSON rows of `Key, Field, Value`;
- Redis hashes as JSON, `{ "{hangfire}:recurring-job:<id>": { "Cron": …, "Job": … } }`;
- a JSON list of recurring jobs as `JobStorage.Current.GetConnection().GetRecurringJobs()` gives (`Id, Cron, Queue, TimeZoneId, Job`).

| Hangfire | Fulow |
|----------|----------|
| Recurring job id | Name and original id |
| `Cron` (five or six fields) | Cron |
| `TimeZoneId` (IANA or Windows) | Time zone |
| `Job`: type and method | Job type `<Class>Job` (with the method when it is not `Execute`/`Run`) on the target worker; a stub per job type |
| `Job`: arguments | Job data `Arg1`, `Arg2`, … (Hangfire stores no names); credentials and connection string passwords become secret references |
| `Queue` | Tag `queue:…` |
| `IJobCancellationToken`, `PerformContext`, `CancellationToken` parameters | Left out: use `context.CancellationToken` |

Jobs are created disabled and **need a worker**: port the method into the stub, run it on the worker, enable the job.

### Quartz.NET

`quartz_jobs.xml` (job scheduling data 2.0), or exports of `QRTZ_JOB_DETAILS`, `QRTZ_TRIGGERS`, `QRTZ_CRON_TRIGGERS`, `QRTZ_SIMPLE_TRIGGERS`, `QRTZ_SIMPROP_TRIGGERS` and `QRTZ_PAUSED_TRIGGER_GRPS`, as CSV or JSON, one file per table named after it (or one JSON object keyed by table name).

| Quartz | Fulow |
|--------|----------|
| Job `group.name` and type | A job per trigger, job type `<Class>Job`, stub per type |
| Job data map (XML) | Job data; credentials become secret references. `JOB_DATA` blobs of the tables are not read |
| `[DisallowConcurrentExecution]` (`IS_NONCONCURRENT`) | Skip; otherwise Queue |
| Cron trigger | Converted cron (see above) and time zone |
| Simple trigger | Interval cron; a repeat count needs attention; a one-time trigger in the future runs once at its time |
| Calendar-interval trigger | Cron from the start time and unit (seconds to years) |
| Daily-time-interval and other triggers | Unsupported |
| Paused triggers or groups | Created disabled |
| Calendars, end times | Needs attention |
| A job without triggers | A job without a schedule, run by triggering it |

### Temporal

**Only schedules are imported.** The workflows they start are code on Temporal workers; Fulow cannot import them, and the plan says so.

Use `temporal schedule list --output json` (or jsonl) or `temporal schedule describe --schedule-id … --output json`. The list output has no task queue or input; the describe output has both.

| Schedule | Fulow |
|----------|----------|
| Schedule id | Name and original id; several specs become several jobs (`id/1`, `id/2`) |
| Structured calendars, calendars, cron strings | Cron |
| Intervals with phase | Interval cron |
| `timezoneName` | Time zone |
| Workflow type | Job type `<Type>Job`, stub |
| Task queue | Worker id (unless a target worker is chosen); tag `task-queue:…` |
| Input payloads (`json/plain`) | Job data `input`; credentials become secret references. Encrypted or binary payloads are not read |
| Paused | Created disabled |
| Overlap policy | `SKIP` → Skip; buffering and the others → Queue |
| Catch-up window under five minutes | Missed runs are skipped |
| Execution timeout | Execution timeout |
| Jitter, pause on failure, limited actions, excluded calendars, end time | Noted |

## API

```http
POST /api/v1/imports/plan
Content-Type: application/json

{
  "source": "Crontab",
  "files": [ { "name": "crontab.txt", "content": "*/5 * * * * curl -fsS https://status.example.com/ping" } ],
  "options": { "timeZoneId": "Europe/Istanbul" }
}
```

`source` is `N8n`, `Kestra`, `Crontab`, `Kubernetes`, `Hangfire`, `Quartz` or `Temporal`. `options` takes `httpWorkerId`, `commandWorkerId`, `sqlWorkerId`, `targetWorkerId`, `timeZoneId` and `crontabFormat` (`user` or `system`).

The plan has `items` (each with `key`, `kind`, `originalId`, `name`, `status`, `action` — `Create`, `Update`, `Skip` or `None` — `summary`, `notes`, `dependsOn` and the `job` or `workflow` it creates), `secrets`, `notes`, `files`, `workers` and `summary`.

`POST /api/v1/imports/apply` takes the same body plus `keys`, the item keys to create (all when empty), and answers with `items` (`result`: `Created`, `Updated`, `Unchanged`, `Changed in Fulow, left as it is` or `Not created`), `secrets`, `triggerTokens` and `summary`. `POST /api/v1/imports/files` answers with the zip of the generated files in base64. `GET /api/v1/imports/items?Source=n8n` lists what earlier imports created.

## Next Steps

- **[Secret References](30-secret-references.md)**: create the secrets the plan lists
- **[Command Worker](27-command-worker.md)**: add the commands in `commands.json`
- **[Your First Worker](04-your-first-worker.md)**: run the Hangfire, Quartz.NET and Temporal stubs
- **[Workflows](20-workflows.md)**: finish the steps that need attention in the builder
