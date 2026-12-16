---
id: jobs-as-code
title: "Jobs as Code"
sidebar_label: "Jobs as Code"
sidebar_position: 125
description: "Keep Milvaion jobs and workflows in version control, promote them from test to prod and apply them from CI with the milvaion CLI or the Terraform provider."
keywords: [milvaion cli, milvaion terraform, jobs as code, workflows as code, gitops scheduler, terraform job scheduler, yaml jobs, promote test to prod]
---

# Jobs as Code

Clicking jobs and workflows together in the dashboard is fine for one environment. Once you have staging and production, or several teams, you want their definitions in Git: reviewed in pull requests, applied by CI, the same in every environment.

Milvaion offers two ways to do that. Both use the regular REST API with an [api key](./24-api-keys.md), so they need nothing extra on the server.

| | **milvaion CLI** | **Terraform provider** |
|---|---|---|
| Definitions | YAML files (`apiVersion: milvaion/v1`) | HCL, `milvaion_job` resources; `milvaion_workflow` takes the same workflow YAML |
| State | None. Jobs and workflows are matched by name on every run | Terraform state |
| Good for | Teams without Terraform, quick scripts, CI checks | Teams that already manage infrastructure with Terraform |
| Also does | `get`, `trigger`, `logs`, `export` | Data sources for jobs and workers |

Pick one tool per job or workflow. If the CLI and Terraform both manage the same one, each will keep undoing the other's changes.

## The Api Key

Create a key under **Settings → API keys** with these permissions:

| Use | Permissions |
|-----|-------------|
| `apply`, `diff`, Terraform | `ScheduledJobManagement.List`, `.Detail`, `.Create`, `.Update`, `.Delete` |
| Workflows in `apply`, `diff`, `export`, `milvaion_workflow` | `WorkflowManagement.List`, `.Detail`, `.Create`, `.Update`, `.Delete`, plus `ScheduledJobManagement.List` to find the jobs steps run |
| Webhook triggers of workflows | `WorkflowManagement.Trigger` as well |
| `get workers`, `milvaion_worker` | `WorkerManagement.List`, `WorkerManagement.Detail` |
| `trigger` | `ScheduledJobManagement.Trigger` |
| `jobs enable`, `jobs disable` | `ScheduledJobManagement.BulkSetActive` (plus `.List` to find jobs by name) |
| `get occurrences`, `logs` | `ScheduledJobManagement.List`, `.Detail` |

A drift check in CI (`milvaion diff --exit-code`) only needs `List` and `Detail`.

An api key works in the project it was created in. Give each environment, and each project, its own key.

## The milvaion CLI

### Install

Download the archive for your platform from the [GitHub releases](https://github.com/Milvasoft/milvaion/releases) tagged `cli-v*`, extract `milvaion` and put it on your `PATH`. Each release has a checksums file to verify the download.

With Go installed you can also build it from source:

```bash
go install github.com/Milvasoft/milvaion/tools/milvaion-cli@latest
```

That installs the binary as `milvaion-cli`; rename it to `milvaion` if you like.

### Log In

```bash
milvaion login --url https://milvaion.example.com --api-key "$KEY"
```

`login` checks the key and saves the URL and key to `milvaion/config.yaml` in your user config directory (`~/.config` on Linux, `~/Library/Application Support` on macOS, `%AppData%` on Windows), readable only by you. Set `MILVAION_CONFIG` to use another file. To keep the key out of your shell history, pipe it in with `--api-key-stdin`.

In CI, skip `login` and set environment variables instead. They override the saved login:

```bash
export MILVAION_URL=https://milvaion.example.com
export MILVAION_API_KEY=...
```

### Describe Jobs in YAML

```yaml
apiVersion: milvaion/v1
kind: Job
metadata:
  name: nightly-invoice-report      # the job's display name, and the key apply matches on
spec:
  description: Sends yesterday's invoices to finance
  tags: [billing, reports]
  worker: reporter-worker            # worker id
  jobName: InvoiceReportJob          # job type on that worker
  cron: "0 0 2 * * *"                # six fields, seconds first: 02:00 every day
  timeZone: Europe/Istanbul          # the cron runs at 02:00 Istanbul time
  missedRunPolicy: RunOnce           # Skip, RunOnce or RunAll
  concurrencyPolicy: Skip            # Skip or Queue
  jobData:                           # any YAML, sent to the job as JSON
    recipients: [finance@example.com]
    format: pdf
  executionTimeoutSeconds: 900
  autoDisable:
    enabled: true
    threshold: 5
    failureWindowMinutes: 60
```

Put several jobs in one file, either as YAML documents separated by `---`, or as a list:

```yaml
apiVersion: milvaion/v1
kind: JobList
items:
  - metadata: {name: cleanup-temp-files}
    spec:
      worker: maintenance-worker
      jobName: CleanupJob
      cron: "0 30 3 * * *"
  - metadata: {name: one-off-migration}
    spec:
      worker: sample-worker
      jobName: MigrateJob
      executeAt: 2026-12-01T22:00:00Z   # one-time job
      active: false
```

Run `milvaion schema` for the full field list. The fields are:

| Field | Notes |
|-------|-------|
| `description` | Free text. |
| `tags` | List of tags. |
| `worker` | Worker id. Changing it replaces the job (see below). |
| `jobName` | Job type on the worker. |
| `cron` | Recurring schedule. Six fields, seconds first. |
| `executeAt` | One-time run, RFC 3339, in the future. Ignored when `cron` is set. Changed in place. |
| `active` | Default `true`. |
| `timeZone` | IANA time zone the cron runs in, e.g. `Europe/Istanbul`. Leave it out and apply leaves the server's zone alone (UTC for a new job). See [Time Zones](./32-time-zones.md). |
| `missedRunPolicy` | `Skip`, `RunOnce` or `RunAll`: what happens to runs missed while the scheduler was down. Leave it out and apply leaves the server's policy alone (`RunOnce` for a new job). See [Scheduling: Missed runs](./31-scheduling.md#missed-runs). |
| `maxCatchUpRuns` | With `RunAll`, the most missed runs that are run, 1 to 100. Leave it out and apply leaves the server's value alone (10 for a new job). |
| `concurrencyPolicy` | `Skip` (default) or `Queue`. |
| `jobData` | Payload. A YAML value or a JSON string. |
| `zombieTimeoutMinutes` | Leave out to use the server default. |
| `executionTimeoutSeconds` | Leave out to use the worker default. |
| `autoDisable` | `{enabled, threshold, failureWindowMinutes}`. Leave it out and apply leaves the server's settings alone. |
| `external`, `externalJobId` | For jobs reported by [Hangfire or Quartz](./18-external-scheduler.md). Changing them replaces the job. |

Leaving out any other field means "the default": removing `description` from the file clears it on the server. `timeZone`, `missedRunPolicy`, `maxCatchUpRuns` and `autoDisable` are the exceptions, so files written before these fields existed do not reset what was set in the dashboard. `export` writes them when they differ from the default.

### Preview and Apply

```bash
milvaion diff -f jobs/
```

```text
~ update nightly-invoice-report (01a1d6f5-59e0-7465-9423-a145e95a45a1)
      cron: "0 0 2 * * *" -> "0 0 3 * * *"
+ create cleanup-temp-files
      worker: "maintenance-worker"
      jobName: "CleanupJob"
      cron: "0 30 3 * * *"
      active: true
      concurrencyPolicy: "Skip"

Plan: 1 to create, 1 to update, 0 to replace, 0 to delete, 4 unchanged.
```

```bash
milvaion apply -f jobs/
```

`-f` takes a file, a directory of `.yaml`/`.yml` files, or `-` for standard input, and can be repeated. Running `apply` twice with the same files changes nothing the second time.

**How jobs are matched.** `metadata.name` is the job's display name, and `apply` looks the job up by it. A name that does not exist yet is created. If two jobs on the server have the same name, `apply` stops and asks you to fix that first, rather than guess.

**Renaming** a job in the file creates a new job under the new name. The old one stays (and keeps its run history) until you run `apply --prune`. To keep the history on the renamed job, rename it in the dashboard first, then in the file.

**Replacements.** The API cannot change `worker`, `external` or `externalJobId` on an existing job. When one of them changes, `apply` creates the new job and then deletes the old one, which drops its run history. It refuses to do that unless you pass `--allow-replace`. If the create fails, the old job is left untouched.

The new job has a new id. Before deleting the old job, `apply` points every workflow step that runs it at the new one, in every workflow on the server, whether or not the workflow is in your files. Only the job of those steps changes: the steps keep their ids and keys, their run history stays attached, and the workflow's conflict fingerprint does not change. If a workflow has an unpublished draft, the draft still runs the old job and `apply` warns about it. If pointing a workflow at the new job fails, the old job is kept so nothing runs a deleted job; delete it by hand once the workflow is fixed.

### Pruning

Every job that `apply` creates or updates gets the tag `managed-by:milvaion-cli`. With `--prune`, `apply` deletes jobs that carry that tag but are no longer in the files:

```bash
milvaion apply -f jobs/ --prune
```

Jobs made in the dashboard do not have the tag, so `--prune` never touches them. When several repositories manage jobs on the same Milvaion, give each its own tag so one repository's prune cannot delete another's jobs:

```bash
milvaion apply -f jobs/ --prune --managed-tag managed-by:billing-repo
```

The tag shows up in the dashboard like any other tag. `export` and `diff` hide it.

### Adopting Existing Jobs

```bash
milvaion export > jobs.yaml
milvaion apply -f jobs.yaml
```

`export` writes the current jobs as `milvaion/v1` YAML, leaving out defaults. The first `apply` of that file only adds the managed tag. From then on, edit the file instead of the dashboard.

`export` takes `--kind job|workflow|all` (default `job`), `--name` (repeatable), `--tag`, `--managed`, and `-o file.yaml`. Jobs reported by external schedulers are left out unless you pass `--include-external`.

### Drift Detection in CI

`diff --exit-code` exits `0` when the server matches the files and `2` when it does not:

```yaml
# .github/workflows/milvaion-jobs.yml
name: Milvaion jobs
on:
  pull_request:
    paths: ['jobs/**']
  push:
    branches: [main]
    paths: ['jobs/**']

jobs:
  jobs:
    runs-on: ubuntu-latest
    env:
      MILVAION_URL: ${{ vars.MILVAION_URL }}
      MILVAION_API_KEY: ${{ secrets.MILVAION_API_KEY }}
    steps:
      - uses: actions/checkout@v4
      - name: Install milvaion
        run: |
          curl -sSL https://github.com/Milvasoft/milvaion/releases/download/cli-v1.0.0/milvaion_1.0.0_linux_amd64.tar.gz | tar xz milvaion
          sudo mv milvaion /usr/local/bin/
      - name: Show changes
        run: milvaion diff -f jobs/
      - name: Apply
        if: github.event_name == 'push'
        run: milvaion apply -f jobs/ --prune
```

### Everyday Commands

```bash
milvaion get jobs                     # --tag, --search, -o json|yaml
milvaion get workers
milvaion get occurrences --job nightly-invoice-report --status Failed --limit 10

milvaion trigger nightly-invoice-report                 # prints the occurrence id
milvaion trigger nightly-invoice-report --follow        # streams logs; exits 1 if the run fails
milvaion trigger nightly-invoice-report --data '{"format":"csv"}' --reason "rerun for audit"

milvaion logs 01a1d6f5-857c-7b21-995d-93ea2aea8ab5
milvaion logs --job nightly-invoice-report -f           # newest run, follow until it finishes

milvaion jobs disable --all                             # every job of the project, in one request
milvaion jobs disable --tag billing                     # every job with the tag
milvaion jobs disable --worker reporter-worker          # every job of the worker
milvaion jobs enable nightly-invoice-report cleanup-temp-files
milvaion jobs enable --all
```

`jobs disable` and `jobs enable` switch many jobs at once through `PUT /api/v1/jobs/active`, the same operation as the bulk action on the Jobs page. External jobs (Hangfire, Quartz.NET) are never switched. Disabled jobs leave the schedule at once; enabled recurring jobs resume at their next cron time, not at a time in the past. The operation is recorded once in the activity log. A later `apply` puts `active` back to what the files say, so use it for incidents and rollbacks, and change the files for anything permanent.

Wherever a command takes a job, you can pass its name or its id.

## Workflows as Code

Workflows go in the same files as jobs. A `kind: Workflow` document holds everything the designer edits: the settings, the schedule, the input schema, the canvas notes, the steps and edges, and the webhook triggers.

```yaml
apiVersion: milvaion/v1
kind: Workflow
metadata:
  name: nightly-etl            # the key apply matches on
spec:
  description: Extract, wait for approval, load
  tags: [etl]
  failureStrategy: StopOnFirstFailure
  schedule:
    cron: "0 0 2 * * *"
    timeZone: Europe/Istanbul
    overlapPolicy: Skip
    maxConcurrentRuns: 1
    input: {day: yesterday}
  inputSchema:
    type: object
    properties:
      day: {type: string}
  steps:
    - key: extract              # unique in the workflow: a-z, 0-9 and _
      job: etl-extract          # the job's display name, not its id
      input: {day: "{{ input.day }}"}
      policy: {maxAttempts: 3, backoff: exponential, backoffSeconds: 30}
    - key: approve
      type: Approval
      config: {title: "Load the extracted data?", approverRoles: [Data Owners], channels: [email]}
    - key: load
      name: Load into the warehouse
      job: etl-load
  edges:
    - {from: extract, to: approve}
    - {from: approve, to: load, fromPort: approved}
  triggers:
    - name: from-ci
      secret: ci_hook_secret    # the name of a project secret, never its value
      rateLimitPerMinute: 10
```

Nothing in the file is a server id, so the same file works on every server:

| In the file | Matched by |
|-------------|------------|
| The workflow | `metadata.name` |
| A step | `key`. A step that keeps its key keeps its id, and the history of its runs, when the workflow changes. |
| The job a `Task` step runs | `job`, the job's display name. It must be unique on the target server. |
| An edge | the keys of the steps it connects |
| A trigger | `name` |
| A secret | its name. Each environment's project needs a secret with that name; its value never leaves the server. |

`milvaion schema` lists the job fields. For workflows, `milvaion export --kind workflow` against a server where the workflow exists is the quickest way to get a correct file: every value equal to the API default is left out, so the export stays short.

Some things stay on the server when the file leaves them out:

| Left out of the file | What apply does |
|----------------------|-----------------|
| `position` of a step | Keeps where the designer put the step. |
| `notes` | Keeps the canvas notes. `notes: []` removes them. |
| `triggers` | Leaves the triggers alone. `triggers: []` deletes them. |

Everything else is managed: a setting missing from the file is set back to its default.

### Other Trigger Kinds

A trigger without `kind` is a webhook. Give `kind` and `config` for the others (`Queue`, `File`, `Database`, `WebSocket`, `Polling` ...); `config` takes the same fields as the API. Secret fields (every field ending in `Secret`, and the values under `secretHeaders`) are written as `secret://name`, and apply refuses a plain value in them, so a password never ends up in a file:

```yaml
  triggers:
    - name: orders-cdc
      kind: Database
      config:
        connectionSecret: secret://orders-db
        tables: [public.orders]
        operations: [insert, update]
```

Export writes them the same way. A trigger whose `kind` changes is deleted and made again. See [Event Triggers](58-event-triggers.md) for the settings of each kind.

### Webhook Trigger Tokens

The server shows a trigger's token once, when the trigger is created, and every environment has its own. Tokens are never exported and never printed, and neither is the trigger's URL path, which contains the token. Pass `--trigger-tokens-file` to save the tokens of the triggers an apply creates to a file only you can read; otherwise rotate the token in the dashboard when you need it.

```bash
milvaion apply -f workflows/ --trigger-tokens-file ~/milvaion-tokens.json
```

### Conflicts

Apply never overwrites somebody else's change silently. It records a fingerprint of what it left on the server in a tag (`milvaion-applied:...`, hidden from exports), and refuses to change a workflow when:

- the workflow was changed on the server since the last apply (moving steps in the designer, or editing notes or triggers the file does not manage, does not count),
- the workflow was not created by apply and differs from the file, or
- the workflow has unpublished draft edits in the designer.

Nothing is changed when any workflow is refused:

```text
~ update workflow nightly-etl (01a239f5-328b-7f2c-b5f8-452f21698d78)
      description: changed in the prod dashboard -> Extract, wait for approval, load
      ~ step extract: policy {"backoff":"exponential","backoffSeconds":30,"maxAttempts":3,"retryOn":"any"} -> {"backoff":"exponential","backoffSeconds":60,"maxAttempts":3,"retryOn":"any"}
      ! conflict: it was changed on the server since the last apply

Error: refusing to overwrite 1 workflow(s): "nightly-etl" (it was changed on the server since the last apply). Nothing was changed. Check the diff, then re-run with --force to overwrite
```

Look at the diff, bring the change into the file if it should stay, and run apply again; or pass `--force` to overwrite it. `--force` also discards a draft.

### Dry Run, Order and Pruning

`apply --dry-run` prints the plan and changes nothing, like `diff`. Apply creates and updates jobs first, so a new step can run a job from the same files, then workflows. With `--prune` it deletes managed workflows that are no longer in the files, and only then managed jobs, so no workflow is left pointing at a deleted job.

### Projects

An api key belongs to one project and always works there. `--project` (or `MILVAION_PROJECT`) sends the project's slug in the `X-Milvaion-Project` header as a safety check: when projects are enabled, the API refuses every request whose key belongs to another project, so a key mix-up cannot change the wrong project. Nothing is changed:

```text
Error: listing jobs: forbidden (403): This api key belongs to another project.
```

```bash
milvaion --project billing apply -f billing/
```

## Promoting from Test to Prod

Because files hold names instead of ids, promotion is applying the same files to the next environment. A typical repository:

```text
milvaion/
  jobs.yaml          # kind: JobList
  workflows/
    nightly-etl.yaml # kind: Workflow
```

**1. Bring what exists in test under version control.** Run once, against test:

```bash
export MILVAION_URL=https://milvaion-test.example.com MILVAION_API_KEY="$TEST_KEY"
milvaion export --kind all -o milvaion/all.yaml
milvaion apply -f milvaion/              # adopts them: only adds the bookkeeping tags
```

**2. Change things in a pull request,** or change them in the test dashboard and export again. `diff` shows what each environment would get:

```bash
MILVAION_URL=https://milvaion-test.example.com MILVAION_API_KEY="$TEST_KEY" milvaion diff -f milvaion/
MILVAION_URL=https://milvaion.example.com      MILVAION_API_KEY="$PROD_KEY" milvaion diff -f milvaion/
```

**3. Apply to test, then to prod,** for example from GitHub Actions with one environment per stage, so prod waits for an approval:

```yaml
# .github/workflows/milvaion.yml
on:
  push:
    branches: [main]
    paths: ['milvaion/**']

jobs:
  apply:
    strategy:
      max-parallel: 1
      matrix:
        stage: [test, prod]
    environment: ${{ matrix.stage }}      # MILVAION_URL and MILVAION_API_KEY are environment secrets
    runs-on: ubuntu-latest
    env:
      MILVAION_URL: ${{ secrets.MILVAION_URL }}
      MILVAION_API_KEY: ${{ secrets.MILVAION_API_KEY }}
    steps:
      - uses: actions/checkout@v4
      - name: Install milvaion
        run: |
          curl -sSL https://github.com/Milvasoft/milvaion/releases/download/cli-v1.0.0/milvaion_1.0.0_linux_amd64.tar.gz | tar xz milvaion
          sudo mv milvaion /usr/local/bin/
      - run: milvaion apply -f milvaion/ --dry-run
      - run: milvaion apply -f milvaion/ --prune
```

What has to exist in prod before the first apply:

- The workers the jobs name, running. Jobs are created on the prod server from the same file; steps find them by name.
- The secrets the triggers and steps name, in the prod project. Apply passes names only.
- The roles and notification channels approval steps name.

A workflow that somebody changed in prod by hand stops the promotion with a conflict instead of being overwritten, and the next apply after `--force` (or after the change is in the files) goes through.

## Importing from Other Schedulers

`milvaion import` moves jobs and workflows from other tools into the key's project (see [Importing](44-importing.md) for what each source maps to):

```bash
milvaion import n8n ./n8n-exports --dry-run          # the plan; nothing changes
milvaion import n8n ./n8n-exports                    # create everything that can be imported
milvaion import crontab crontab.txt --time-zone Europe/Istanbul
milvaion import kubernetes ./manifests --key job:billing/invoice-export
milvaion import hangfire hash.csv --target-worker billing-port --files-out stubs.zip
kubectl get cronjobs -A -o json | milvaion import k8s -
```

| Flag | Meaning |
|------|---------|
| `--dry-run` | Print the plan: every item as converted, needs attention or unsupported, what to finish, the secrets to create and the generated files. |
| `--key KEY` | Import only these items (repeatable). The workflows they run come along. |
| `--http-worker`, `--command-worker`, `--sql-worker` | Workers for HTTP, command and SQL jobs. Default: the registered ones. |
| `--target-worker` | Worker for ported Hangfire, Quartz.NET and Temporal jobs. |
| `--time-zone` | Time zone of schedules that name none. |
| `--crontab-format` | `user` or `system`; detected by default. |
| `--files-out FILE.zip` | Save the generated files: C# job stubs, `commands.json`, `sql-connections.json`. |
| `-o json\|yaml` | Print the plan or report as JSON or YAML. |

`<file|dir>` may be repeated; directories are read recursively, hidden files are skipped, `-` reads standard input. The key needs `ImportManagement.Plan` for `--dry-run` and `--files-out`, and `ImportManagement.Apply` plus `ScheduledJobManagement.Create` and `WorkflowManagement.Create` (and `.Update`, and `WorkflowManagement.Trigger` for webhook triggers) to import.

Importing the same files again does not duplicate anything: unchanged items are skipped, changed ones updated in place, and items changed in the dashboard since are left alone. Imported items are not managed by `apply`; export them (`milvaion export`) to bring them under version control.

## The Terraform Provider

### Configure the Provider

```hcl
terraform {
  required_providers {
    milvaion = {
      source  = "milvasoft/milvaion"
      version = "~> 1.0"
    }
  }
}

provider "milvaion" {
  url = "https://milvaion.example.com"
  # api_key = var.milvaion_api_key   # or set MILVAION_API_KEY
}
```

`url` and `api_key` fall back to `MILVAION_URL` and `MILVAION_API_KEY`. Keep the key out of `.tf` files.

### Define Jobs

```hcl
data "milvaion_worker" "reporter" {
  worker_id = "reporter-worker"
}

resource "milvaion_job" "invoice_report" {
  name              = "nightly-invoice-report"
  description       = "Sends yesterday's invoices to finance"
  tags              = ["billing", "reports"]
  worker_id         = data.milvaion_worker.reporter.worker_id
  job_name          = "InvoiceReportJob"
  cron_expression   = "0 0 2 * * *"
  time_zone         = "Europe/Istanbul"
  missed_run_policy = "RunOnce"

  job_data = jsonencode({
    recipients = ["finance@example.com"]
    format     = "pdf"
  })

  execution_timeout_seconds = 900

  auto_disable = {
    threshold              = 5
    failure_window_minutes = 60
  }

  lifecycle {
    # Fail the plan early if the worker does not offer this job type.
    precondition {
      condition     = contains(data.milvaion_worker.reporter.job_names, "InvoiceReportJob")
      error_message = "reporter-worker does not offer InvoiceReportJob."
    }
  }
}
```

| Attribute | Notes |
|-----------|-------|
| `name` | Required. Display name. |
| `description`, `tags`, `job_name`, `cron_expression`, `execute_at` | Updated in place. |
| `worker_id`, `is_external`, `external_job_id` | Changing them replaces the job (see below). |
| `is_active` | Default `true`. |
| `concurrent_execution_policy` | `Skip` (default) or `Queue`. |
| `time_zone` | IANA time zone of the cron expression. Leave it out to keep the server's zone (UTC for a new job); the value is read into state either way. |
| `missed_run_policy` | `Skip`, `RunOnce` or `RunAll`. Leave it out to keep the server's policy (`RunOnce` for a new job). |
| `max_catch_up_runs` | With `RunAll`, 1 to 100. Leave it out to keep the server's value (10 for a new job). |
| `job_data` | JSON string. Use `jsonencode()`. Key order and whitespace do not cause diffs. |
| `zombie_timeout_minutes`, `execution_timeout_seconds` | Leave out to use the defaults. |
| `auto_disable` | Leave it out to keep whatever the server has. Removing it later stops managing it; it does not reset it. |

Terraform tracks jobs by id, not by name, so renaming a `milvaion_job` updates it in place and keeps its history.

**Replacements.** A change to `worker_id`, `is_external` or `external_job_id` shows in the plan as an update with a warning, and `id` becomes `(known after apply)`. The provider does the replacement itself, the way `milvaion apply` does, rather than letting Terraform destroy the job and create it again: it creates the new job, points every workflow step that runs the old job at it (in every workflow on the server, whether Terraform manages it or not), and only then deletes the old job. Workflows keep running and `milvaion_workflow` shows no drift. Runs recorded under the old job are not moved. An unpublished workflow draft still runs the old job, and apply warns about it. If pointing a workflow at the new job fails, the old job is kept and apply fails with its id; delete it by hand once no workflow runs it. `lifecycle { create_before_destroy = true }` is not needed.

### Define Workflows

`milvaion_workflow` takes the same `kind: Workflow` YAML as the CLI, so a file can move between the two tools, and `milvaion export --kind workflow --name ...` writes one.

```hcl
resource "milvaion_job" "extract" {
  name            = "etl-extract"
  worker_id       = "sql-worker"
  job_name        = "SqlQueryJob"
  cron_expression = "0 0 0 1 1 *"
}

resource "milvaion_workflow" "nightly_etl" {
  manifest = file("${path.module}/workflows/nightly-etl.yaml")

  # Steps find jobs by name; make Terraform create the jobs first.
  depends_on = [milvaion_job.extract]
}

output "nightly_etl_hook_token" {
  value     = milvaion_workflow.nightly_etl.trigger_tokens["from-ci"]
  sensitive = true
}
```

| Attribute | Notes |
|-----------|-------|
| `manifest` | Required. One `kind: Workflow` document. Positions, notes and triggers it leaves out stay as they are on the server. |
| `force` | Default `false`: the apply fails when the workflow was changed outside Terraform since the last apply, or has a draft. `true` overwrites it. |
| `trigger_tokens` | Sensitive. Tokens of the triggers Terraform created, by trigger name. |
| `id`, `name` | Computed. |

When the workflow drifts, the refresh puts the server's version of what the manifest manages into the state, so the plan shows the difference as a change of `manifest`. Import a workflow by id; its whole definition becomes the manifest in the state, which `terraform state show` prints for you to copy into a file.

### Import Existing Jobs

```bash
terraform import milvaion_job.invoice_report 01a1d6f5-59e0-7465-9423-a145e95a45a1
```

Or, with Terraform 1.5 and later:

```hcl
import {
  to = milvaion_job.invoice_report
  id = "01a1d6f5-59e0-7465-9423-a145e95a45a1"
}
```

`milvaion get jobs` lists the ids.

### Data Sources

```hcl
# Look a job up by name (it must be unique) or by id.
data "milvaion_job" "cleanup" {
  name = "cleanup-temp-files"
}

# A registered worker: status, version, job_names, routing_patterns, instance_count.
data "milvaion_worker" "maintenance" {
  worker_id = "maintenance-worker"
}

output "cleanup_schedule" {
  value = data.milvaion_job.cleanup.cron_expression
}
```

## Things to Know

- **Cron has six fields.** Milvaion cron expressions start with seconds: `0 */5 * * * *` is every five minutes. Both tools reject five-field expressions before calling the API.
- **Workers must be running.** Milvaion checks that the worker exists, is active and offers the job type when a job is created. Start the worker before you apply.
- **Times are UTC.** `executeAt` / `execute_at` accept any offset and store UTC. A cron expression runs in UTC unless the job has a `timeZone` / `time_zone`.
- **Edits in the dashboard are drift.** For jobs, the next `apply` puts the file's values back. Pausing a job in the dashboard during an incident is fine, but expect the next deploy to switch it on again unless the file says `active: false`. For workflows, apply refuses instead (see [Conflicts](#conflicts)).
- **Renaming is a new workflow for the CLI.** The CLI matches by name, so a renamed workflow is created again; delete the old one, or let `--prune` do it. Terraform tracks the id and renames in place.
- **A step key is its identity.** Renaming a key replaces the step, and its earlier runs stay with the old one.
- **Applying publishes.** The definition in the file becomes the published version at once. Runs that are in progress keep the version they started with.

## Next Steps

- **[Api Keys](./24-api-keys.md)**: create and rotate the key the tools use
- **[MCP Server](./25-mcp-server.md)**: ask an AI assistant about the jobs you deployed
- **[Workflows](./20-workflows.md)**: what the steps, edges and settings in a workflow file mean
