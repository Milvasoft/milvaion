---
id: workflows
title: Workflows
sidebar_position: 55
description: Build multi-step job pipelines with conditional branching, data passing, and DAG-based orchestration using Fulow Workflows.
---

# Workflows

Workflows let you chain jobs into a **directed acyclic graph (DAG)**. Steps run scheduled jobs, route by expressions, wait for events, people or time, run other workflows (once or for every item of a list), act in apps such as Gmail or WhatsApp, read and write files, search knowledge bases and let an AI agent work; the engine coordinates execution order, data passing, branching and failure handling.

## What Is a Workflow?

A workflow is a named, versionable pipeline made up of:

| Concept | Description |
|---------|-------------|
| **Step** | A node in the DAG: a Task that runs a job, or one of the other [node types](#node-types) |
| **Edge** | A directed connection from one step to another |
| **Run** | A single execution instance of the workflow |
| **Input** | The job data of a step, with expressions that read the results of earlier steps |

---

## Core Concepts

### Node Types

Every step in a workflow is one of these node types:

| Type | Description |
|------|-------------|
| **Task** |  Dispatches a scheduled job. This is the primary building block. |
| **Condition** |  Evaluates an expression and routes execution through a `true` or `false` port. Does not run a job. |
| **Switch** | Routes execution through the port of the first case whose expression is true, or `default`. Does not run a job. |
| **Merge** | Joins branches: waits for all of them, for any of them, or for a number of them. Does not run a job. |
| **Delay** | Waits for a number of seconds or until a date. Does not run a job. |
| **WaitForEvent** | Waits for an event sent to the API, or until its timeout. Does not run a job. |
| **Approval** | Waits for people to approve or reject, or until its timeout. Does not run a job. |
| **SubWorkflow** | Runs another workflow of the project and waits for that run. Does not run a job itself. |
| **ForEach** | Runs the steps inside its box, or another workflow of the project, once for every item of a list, some at a time, and waits for all of them. |
| **TryCatch** | Runs the steps inside its box as one block; when one of them fails it goes on through its `error` port (the catch branch) instead of failing the run. Does not run a job itself. |
| **Agent** | An AI agent: a model that uses jobs, workflows and tools of MCP servers until it answers. |
| **Transform** | Reshapes the results of earlier steps with a JSONata expression, or a Filter, Map or Aggregate, inside the engine. Does not run a job. |
| **File** | Reads a CSV, Excel or JSON file into rows, or writes rows to a new file, inside the engine. Does not run a job. The palette offers it as **Read file** and **Write file**. |
| **KvStore** | Reads, sets, calculates with or deletes a value of the project's key/value store, inside the engine. Does not run a job. |
| **Knowledge** | Adds a document to a knowledge base, searches one, or deletes documents. Does not run a job. |

> **Condition**, **Switch**, **Merge** and **Delay** are *virtual nodes*: they control flow without dispatching any job. **WaitForEvent**, **Approval**, **SubWorkflow**, **ForEach**, **TryCatch** and **Agent** wait: they stay `Running` until what they wait for happens, without holding a worker. **Knowledge** nodes are run by a service of the API beside the engine, since they call an embedding model.
>
> A step that runs an action of an app (Gmail, WhatsApp, Notion, …) is a Task on the HTTP worker; see [Apps in the Workflow Builder](39-connectors.md#apps-in-the-workflow-builder). Web scraping is a Task too; see [Web Scraping](#web-scraping).

### Edges and Ports

Edges connect nodes and define execution order. They can carry optional **source ports** for conditional routing:

```
Step A ──────────────────► Step B         (unconditional)

Condition ──── true  ────► Step B
           └── false ────► Step C         (conditional)
```

| Node | Ports |
|------|-------|
| Task | `success`, `error` |
| Condition | `true`, `false` |
| Switch | one per case, `default` |
| Merge, Delay | `out` |
| WaitForEvent | `received`, `timeout` |
| Approval | `approved`, `rejected`, `timeout` |
| SubWorkflow | `success`, `error` |
| ForEach | `done`, `error` |
| Agent | `success`, `error` |
| Transform, File, KvStore, Knowledge | `success`, `error` |

An edge without a port follows every outcome except a failure: on a Task, SubWorkflow and Agent that is `success`, on a ForEach `done`. A port that does not exist is rejected on save.

A step whose incoming edges all come from branches that were not taken is skipped, and so is everything after it, up to a step that another branch also leads to.

### Runs

Each time a workflow is triggered (manually or by cron), a **WorkflowRun** is created. It tracks:

- Overall status (`Pending` → `Running` → `Completed / Failed / PartiallyCompleted / Cancelled`)
- Start/end time, total duration
- Individual step statuses: one `JobOccurrence` per Task step, and a step run for every step and node
- Trigger reason
- For a run that a SubWorkflow, ForEach or Agent step started: `parentRunId`, `parentStepId` and `depth` (the list has `parentRunId`). Such runs are in the run lists too.

The run page follows a running workflow live. The panel under the graph has a **Timeline** of when each step ran and the **Logs** and output of the step selected in the graph or the timeline; large outputs open in chunks. The **Logs** tab lists what happened to every step, steps that run no job included. Steps the engine runs itself (File, KvStore) show their output in the step panel like Task steps. A connection shows how many items its source step returned: the length of a JSON array, or 1 for any other result.

---

## Workflow Settings

When creating or editing a workflow, the following settings are available:

| Setting | Description |
|---------|-------------|
| **Name** | Display name (required) |
| **Description** | Optional human-readable description |
| **Tags** | Comma-separated labels for filtering |
| **Active** | Whether the workflow can be triggered |
| **Cron Expression** | 6-field cron for automatic scheduling (e.g. `0 0 9 * * *` = daily at 9:00 AM). Leave empty for manual-only. |
| **Failure Strategy** | How the engine handles step failures (see below) |
| **Max Step Retries** | Number of times the engine runs a failed step again before its failure counts, with either failure strategy. Above 0 the engine owns the retries of steps without a [policy](#step-policy): the worker makes none of its own, so the job's own retry setting does not multiply with it. At 0 a step without a policy keeps the retries of its job. These retries wait 10 seconds before the first, then twice as long each time, at most 5 minutes; give the step a policy for other waits. |
| **Max Retry-After** | Number of times a step may be rerun at the time its job asked for (see [Retry at a Specific Time](#retry-at-a-specific-time)). Default 10. Not counted against Max Step Retries. |
| **Time Zone** | IANA time zone of the cron expression, for example `Europe/Istanbul`. Default UTC. |
| **Schedule Input** | The [input](#run-input) of scheduled runs |
| **Overlap Policy** | What happens to a run that is due while as many runs as allowed are active (see [Overlapping Runs](#overlapping-runs)). Default `Allow`. |
| **Max Concurrent Runs** | How many runs may be active at once, with `Skip` and `Queue`. Empty = 1 |
| **Deadline (seconds)** | A run that has not finished this long after it was due raises the alert `WorkflowDeadlineMissed`, once. The run goes on. |
| **Timeout (seconds)** | Maximum total duration. The run is cancelled if exceeded. `null` = no timeout. |
| **Expose as Tool** (`exposeAsTool`) | Whether AI clients outside workflows (the MCP server) may start the workflow as a tool, with its description and input schema. Off by default. Not versioned. An Agent step does not need it: it may call any active workflow its author added as one of its tools. |

### Overlapping Runs

| Policy | Behavior when the limit is reached |
|--------|-----------------------------------|
| `Allow` | Runs overlap freely. There is no limit. |
| `Skip` | The run does not start. A manual, MCP or webhook trigger is rejected; a scheduled run appears in the history as `Cancelled` with the reason. |
| `Queue` | The run stays `Pending` and starts when another one has finished, in the order the runs were due. |

### Failure Strategies

| Strategy | Behavior |
|----------|----------|
| **Stop on First Failure** | The entire workflow stops when any step fails. Running steps are cancelled, pending steps are skipped and the run is `Failed`. |
| **Continue on Failure** | Independent parallel branches keep running. Only steps that depend on the failed step, directly or through other steps, are skipped. That includes a Merge node with a failed branch, unless it waits for any or a number of branches and has enough without it. |

With both strategies a step has failed once its retries are used up: those of its [policy](#step-policy), or the workflow's **Max Step Retries**.

An edge from the `error` port of a Task, SubWorkflow, ForEach or Agent handles its failure, with either strategy: the run goes on along that edge, the steps after `success` are skipped, and the run does not fail because of this step.

With **Continue on Failure**, a Condition node right after a step can handle its failure: if the expression reads that step's `status` or `error` (for example `{{ steps.load.status == 'Failed' }}`), the condition is evaluated and routes to its `true` or `false` port instead of being skipped.

---

## Step Settings

Each Task step has the following configuration:

| Setting | Description |
|---------|-------------|
| **Step Name** | Label shown in the DAG builder and run history |
| **Job** | Which scheduled job this step executes |
| **Delay (seconds)** | Wait this many seconds after dependencies complete before dispatching; 0 to a year |
| **Key** | The name expressions use for this step |
| **Input** | Job data of this step, merged over the job's own data (see [Step Keys and Input](#step-keys-and-input)) |

Condition steps additionally have a **Condition Expression** field (see [Condition Nodes](#condition-nodes)).

### Turning a Step Off

To leave a step out for a while without deleting it, select it and press **D**, or choose **Turn off** in its menu or on its toolbar. Several selected steps are turned off together; **D** again turns them back on.

- A step that is off does not run. When the run reaches it, it is marked **Skipped** and the run goes on along its success path, as if it had succeeded without a result. Its error, timeout and rejected paths are not taken.
- Expressions that read the step get no result, so later steps that use `{{ steps.<key>.result }}` should allow for that.
- Conditions, switches and merges cannot be turned off: they decide which path the run takes. A workflow that marks one as off is not saved.
- The card is dashed and faded with an **Off** badge. Turning a step off or on is a change like any other: it is saved with the workflow and shows in its version history.

---

## Run Input

The **Run Workflow** dialog has a form for the input, made from the input schema (required fields first), or a JSON editor.

A run can have an **input**: JSON that is passed when it is triggered and that expressions read as `input`. It is stored with the run.

The workflow's `inputSchema` is a JSON Schema the input must match. Supported keywords: `type`, `properties`, `required`, `additionalProperties`, `items`, `enum`, `const`, `pattern`, `minLength`, `maxLength`, `minimum`, `maximum`, `exclusiveMinimum`, `exclusiveMaximum`, `minItems`, `maxItems`, `uniqueItems`, `minProperties`, `maxProperties`, and annotations such as `title` and `default` (which is not applied). Any other keyword is rejected on save. Without a schema every JSON value is accepted.

- **Manual trigger and MCP:** `input` of the trigger request, also with `executeAt`.
- **Cron schedule:** the workflow's `scheduleInput`. It is checked when the schedule, its input or the schema is saved.
- An input that does not match is rejected; the message names the fields, never the values. The largest input is 256 KB. A missing input counts as `{}` for the check.

---

## Step Keys and Input

Every step has a **key**: 1 to 50 lowercase letters, digits and underscores, starting with a letter, unique in the workflow. Expressions name steps by it. A new step sent without a key gets one made from its name; an existing step must be sent with its key.

A Task step's **input** is a JSON object merged over the job's own data. Texts in it may hold [expressions](#expressions):

```json
{
  "amount": "{{ steps.extract_prices.result.price }}",
  "title": "Invoice for {{ steps.extract_prices.result.item.name }}",
  "smtpPassword": "{{secret:smtp-password}}"
}
```

A step's job data is built in this order; later entries overwrite earlier ones:

1. The job's own data
2. The step's input. Objects are merged, everything else (lists included) is replaced
3. `stepJobData` sent when the run was triggered (top-level keys)

`{{secret:name}}` stays in the job data and is resolved at dispatch. Data of other steps cannot bring in a secret reference: that fails the step.

Input is checked when the workflow is saved: it must be an object, every expression must parse, and it may only name steps that come before this one. At run time an input that cannot be evaluated fails the step.

---

## Step Policy

A Task step may have a policy:

```json
{ "maxAttempts": 5, "backoff": "exponential", "backoffSeconds": 10, "maxBackoffSeconds": 300, "timeoutSeconds": 60, "retryOn": "any" }
```

| Field | Description |
|-------|-------------|
| `maxAttempts` | Attempts, the first one included (1 to 100) |
| `backoff` | `fixed`, or `exponential`: doubles every time |
| `backoffSeconds` | Wait before the second attempt. 0 = none |
| `maxBackoffSeconds` | Longest wait of an exponential backoff (at most 7 days) |
| `timeoutSeconds` | Time limit of one attempt. Empty uses the job's |
| `retryOn` | `any`, or `transient`: timeouts, lost workers and failed dispatches only |

- With a policy the engine owns the retries and the workflow's **Max Step Retries** does not apply. The worker makes no retries of its own for the step (worker SDK versions released with Fulow 2.0; an older worker still makes its own).
- A permanent job error (`PermanentJobException` and its equivalents) is never retried, with or without a policy.

---

## Condition Nodes

A Condition node has one expression in its configuration and routes execution through its `true` or `false` port:

```json
{ "expression": "{{ steps.check_stock.result.count > 0 && steps.check_stock.status == 'Completed' }}" }
```

- The text must be exactly one `{{ … }}`.
- The expression must give `true`, `false` or `null` (which counts as false). Anything else, or an expression that cannot be evaluated, fails the condition step, and the failure strategy applies. It never defaults to `true`. A failed condition is not retried.

### Condition Rules

In the builder a condition can be built from rules instead of written (**Rules** or **Expression** in the step panel). A rule picks a field of an earlier step (its `status`, its whole result, a field of its result, or the **count** of a list's items), a comparison and a value:

| Comparison | Comparison |
|------------|------------|
| is, is not | contains, does not contain |
| is greater than, is at least | starts with, ends with |
| is less than, is at most | is empty, is not empty |
| is true, is false | |

**Goes out of true when** all of the rules are met, or any of them. The rules write the expression, which is previewed with the data of the last run:

```json
{
  "expression": "{{ length(steps.read_file.result.rows ?? '') > 3 && steps.read_file.status == 'Completed' }}",
  "rules": {
    "join": "and",
    "items": [
      { "field": { "ref": "steps.read_file.result.rows", "label": "Read file › rows (count)", "count": true, "status": false }, "operator": "gt", "value": "3" },
      { "field": { "ref": "steps.read_file.status", "label": "Read file › status", "count": false, "status": true }, "operator": "eq", "value": "Completed" }
    ]
  }
}
```

The engine reads only `expression`; `rules` is kept so the builder can show them again. An expression edited by hand opens as an expression, and changing the rules replaces it. Fields of a step show up once it has run: test the step before to pick its fields (see [Test Runs](#test-runs)).

## Switch, Merge and Delay Nodes

```json
{ "cases": [ { "port": "small", "expression": "{{ steps.load.result.count < 10 }}" }, { "port": "large", "expression": "{{ steps.load.result.count >= 1000 }}" } ] }
{ "mode": "any" }
{ "mode": "count", "count": 2 }
{ "seconds": 60 }
{ "until": "{{ steps.load.result.publishAt }}" }
```

- **Switch**: the cases are tried in order; expressions follow the rules of conditions. Port names have the form of step keys. The builder calls it **If / else**: its card shows the first case as `if`, the others as `else if`, each with its expression and its own output, and `default` as `else`. Each branch can lead to a different step.
- **Merge**: `all` (the default) waits until every branch has ended and goes on if at least one was taken. `any` and `count` go on as soon as enough branches have arrived; the others keep running.
- **Delay**: `seconds` is a number or an expression, `until` an ISO 8601 date or an expression. A number of seconds is at most a year (31622400). The wait counts from the end of the step before. A date that has passed does not wait.
- In the expressions of these nodes and of conditions, `now()` is the time the node became ready.

## WaitForEvent Nodes

```json
{ "eventName": "order.paid", "correlation": "{{ input.orderId }}", "timeoutSeconds": 86400 }
```

- `eventName` is required: 1 to 100 characters, no expressions. `correlation` is optional: a text or an expression, evaluated once when the node starts to wait (at most 200 characters). `timeoutSeconds` is optional, 1 to a year; without it the node waits until the run ends.
- An event is sent with `POST /api/v1/workflows/events` (Trigger permission; MCP tool `send_workflow_event`):

  ```json
  { "eventName": "order.paid", "correlation": "o-1", "payload": { "amount": 50 } }
  ```

  It reaches the waiting nodes of the caller's project with that name, and with that correlation; a node without a correlation takes any event of the name. The answer is how many nodes took it. An event is taken once; an event for which nobody waits is dropped. The payload is at most 256 KB.
- The node then takes `received`, and `steps.<key>.result` is the payload. Without an event it takes `timeout` when the time is up, with no result.
- A correlation that cannot be evaluated fails the node, and so does one that evaluates to nothing (null, empty or only spaces): it would otherwise take any event, or none. The run detail shows a waiting node as `Running` with `eventName`, `correlation` and `wakeAt`.

In the builder, **Wait for event** is under *Flow control*. Its panel has the event name, the correlation (with the field picker) and an optional timeout; its card shows the event and correlation and has the ports `received` and `timeout`. An edge without a port follows both.

On the run page a waiting node is shown as **Waiting**, with when its timeout ends. Selecting it shows the event, the correlation, since when it waits and when it times out; a finished one shows whether it received the event or timed out, and the payload as its output. Users with the Trigger permission get **Send event** there: the name and correlation are filled in from the node, and the payload is optional JSON. Like the API call, the event reaches every waiting node of the project with that name and correlation, not only the selected one. The page checks a waiting run every few seconds, so an event sent from elsewhere shows up without a reload.

## Approval Nodes

```json
{
  "title": "Pay {{ steps.invoice.result.total }}",
  "message": "Invoice {{ steps.invoice.result.number }}",
  "form": { "type": "object", "required": ["reference"], "properties": { "reference": { "type": "string" } } },
  "approverRoles": ["finance"],
  "allowLinkDecision": false,
  "channels": ["Finance mail"],
  "timeoutSeconds": 172800
}
```

- `title` is required; `title` and `message` may hold expressions, evaluated when the node starts to wait. `form` is an optional JSON Schema (the keywords of the run input) the approver fills in to approve. `approverRoles` names the roles that may answer, for the installation or in the project of the run; super admins are no exception. `allowLinkDecision` (default `false`) lets whoever holds a link answer without signing in. Links are only sent on the approval's `channels`, so an approval needs roles, or this with at least one channel; otherwise nobody could answer and it is not saved. `channels` names notification channels of the project, or global ones. `timeoutSeconds`: 1 to a year.
- When the node starts to wait, every channel gets the title, the message and a link (see [Approval Links](12-security.md#approval-links)). A link without a timeout works 30 days. A channel that fails is logged; the approval can still be answered in Fulow. The link of an e-mail channel names its addresses; a channel whose address is a secret (a webhook URL, a bot token) is named by the channel name.
- The run detail shows, on the step run of an Approval, `approval: { title, message, channels, sentTo: [{ channel, address, sentAt }] }` to anybody who may read the run: the evaluated text and the channels that took the message (`address` only for e-mail channels). Who may answer and the form are only in the approvals list.
- In Fulow: `PATCH /api/v1/workflows/approvals` `{ workflowId?, runId? }` lists the approvals of the project that the signed-in user holds an approver role of: `{ approvalId, runId, workflowId, workflowName, stepKey, title, message, form, approverRoles, startedAt, expiresAt }`. `POST /api/v1/workflows/approvals/respond` `{ approvalId, approved, comment, form }` answers; the form is checked against the schema when it approves.
- An approval is answered once. The node then takes `approved` or `rejected`, and `steps.<key>.result` is `{ approved, comment, form, respondedBy (user or link), userName, channel, address, respondedAt }`; for a link, `channel` and `address` are those the link was sent to. Without an answer it takes `timeout`; an answer after that is refused.

In the builder, **Approval** is under *Flow control*. Its panel has the title and message (with the field picker), the approver roles and the notification channels (picked from the lists, or typed), **Allow answers through links without signing in** with a warning of what that allows, the approval form (edited like the input schema, by field or as JSON) and an optional timeout. The panel says so when nobody could answer. The card shows the title and who answers, and has the ports `approved`, `rejected` and `timeout`; an edge without a port follows all three.

**Approvals** in the menu lists the approvals that wait for the signed-in user, with their number beside it. Each shows the title and message as asked, the workflow and step, since when it waits and the time left, and the form to approve. Approve stays disabled until the required fields of the form are filled; rejecting needs no form. A comment is optional.

On the run page a waiting approval is shown as **Awaiting approval**. Selecting it shows what it asks, the approver roles, the channels and when it times out; an approver answers it there with the same form as in the inbox. Others see why they cannot. Everyone who can read the run sees the title and message as they were asked, the channels and where the message was sent (`approval` of the step run). An answered approval shows who answered (the user, or the link with its channel), when, the comment and the form.

---

## SubWorkflow Nodes

```json
{ "workflowId": "0193a0b0-0000-7000-8000-000000000001", "version": 3 }
```

The step's **Input** (with expressions, like a Task's) is the input of the run it starts.

- `workflowId` names a workflow of the same project; `version` is optional and defaults to the published version when the step starts. The node has no `timeoutSeconds`: the run it starts has the timeout of its own workflow.
- When the node starts, the engine starts a run of that workflow with the input; the run follows the overlap policy of its workflow. The run records `parentRunId`, `parentStepId` and `depth`; the step run records `childRunId`. Runs can be nested 5 deep.
- When that run completes (or partially completes), the node takes `success` and `steps.<key>.result` holds the results of its last steps (the steps no edge leaves), by key: `{ "<key>": <result>, … }`. When it fails, is cancelled or times out, the node fails with its error and takes `error`; that includes a run cancelled on its own, from its run page or the API, which fails the node with `The run ended Cancelled: <reason>`.
- A run that cannot start fails the node at once: the workflow does not exist in this project, is not active, has no such version or no steps, a Task has no job, the input does not fit its schema, or the nesting is too deep.
- When the run that started it ends (it is cancelled, fails or times out), the run started by the step is cancelled too.
- An `error` edge handles the failure, as on a Task: the run does not fail because of it.



In the builder, **Sub-workflow** is under *Actions*. Its panel picks the workflow (from the workflows of the project, without the one being edited) and the version: the one published when the step starts, or a fixed one. The input is edited like a Task's, and offers the fields of that version's input schema; the panel names its required fields. The card shows the workflow and the version.

On the run page, a Sub-workflow step links to the run it started (**Open its run**, and in the step list). A run started by one says so above its details, with a link to the step and the run that started it. In the runs of a workflow, such a run is marked **Sub-run of** with a link to that run. `/workflow-runs/<runId>` opens any run by its id.

---

## ForEach Nodes

```json
{ "workflowId": "0193a0b0-0000-7000-8000-000000000001", "items": "{{ steps.load.result.orders }}", "concurrency": 5 }
```

The step's **Input** is the input of the run of each item, and reads the item as `item` and its position (from 0) as `index`: `{ "orderId": "{{ item.id }}" }`. Without an Input, an item that is an object is the input itself, and any other item is given as `{ "item": … }`.

- `items` is one expression that gives a list, evaluated when the node starts; at most 1000 items. `concurrency` (1–50, default 5) is how many runs of items may be active at once; the next item starts when one ends. `workflowId` and `version` are as on a SubWorkflow, and there is no `timeoutSeconds`.
- Every item is a step run of the node with its number (from 1) as its iteration, and the run detail lists them under the step: `iterations: [{ iteration, status, childRunId, error, startedAt, endedAt }]`. The run of an item has `parentRunId` and `parentStepId`, and the item's number is stored with it; the item lists its `childRunId`.
- When every item has ended, `steps.<key>.result` is the list of the results of their runs (as on a SubWorkflow: the results of their last steps, by key), in the order of the items, with `null` for an item whose run failed. All succeeded: the node takes `done`. One failed: the node fails with `n of m items failed. Item k: <error>`, takes `error`, and has the same result.
- An item whose run cannot start (its input does not fit the workflow's schema, the workflow is not active, …) fails alone; the other items still run. So does an item whose run is cancelled on its own. A list without items gives `done` at once with `[]`.
- When the run of the node ends, the runs of its items that are still active are cancelled.


In the builder, **For each** is under *Actions*. Its panel picks the workflow and version like a Sub-workflow, and has **Items** (one expression; against the last run it says how many items it gives and shows the first), **At a time** (the concurrency) and the input of each run. In that input the field picker offers `item` (with the fields of the first item of the last run), `index`, the run input and the steps before; the previews read the first item as `item` and 0 as `index`. The card shows the workflow, the version and how many at a time.

On the run page the card shows how many items ended and failed (`4/10 · 1 failed`). Selecting the step shows a progress bar and every item with its status, a link to its run, how long it took and its error; the page checks the run every few seconds while items run. In the step list the row says how many items ended.

---

## Steps Inside a Box (ForEach and TryCatch)

A ForEach can run steps drawn inside it instead of another workflow, and a TryCatch always does. On the canvas such a node is a **box**: its card in the top left corner and its steps under it. The steps inside are stored with the node, in `config.body`:

```json
{
  "items": "{{ steps.load.result.orders }}",
  "concurrency": 5,
  "body": {
    "steps": [
      { "id": "0193a0b0-0000-7000-8000-000000000011", "key": "fetch", "stepName": "Fetch order", "nodeType": 0, "jobId": "…", "input": { "id": "{{ input.id }}" } },
      { "id": "0193a0b0-0000-7000-8000-000000000012", "key": "save", "stepName": "Save order", "nodeType": 0, "jobId": "…" }
    ],
    "edges": [ { "sourceStepId": "0193a0b0-0000-7000-8000-000000000011", "targetStepId": "0193a0b0-0000-7000-8000-000000000012" } ]
  }
}
```

- A ForEach holds either `body` or `workflowId`, not both. Its `items`, `concurrency` and Input work as with a workflow; the steps inside read the input of each item as `{{ input }}`.
- A TryCatch has only `body`, and optionally an Input: what the steps inside read as `{{ input }}`. Without one they read the input of the run. Its ports are `success` and `error`.
- The steps inside a box read `input` and each other, not the steps outside it; connections stay inside the box, and the box itself connects to the steps around it. A body has 1 to 100 steps, every one with its own `id` and a key unique in the workflow, and no loop. Every node type can be inside a box, a box too; inline and app steps cannot yet (give them a job).
- The engine runs a body as a run of its own: a child run of the same workflow, with `parentRunId` and `parentStepId`, once for a TryCatch and once per item for a ForEach. Its result is that of a SubWorkflow: the results of its last steps, by key. These runs do not count against the workflow's overlap limit; the run list shows them with the workflow's other runs.
- When a step inside a TryCatch fails, the body's run fails and the TryCatch takes `error`; `steps.<key>.error` names the failure. Without an edge on `error` the run fails as with any failed step.

In the builder, **Try / catch** and **For each (steps inside)** are in the *Flow* section of the add-step panel; a For each's panel switches between **Steps inside** and **Another workflow**. Drag a step onto a box to put it in, and out of the box to take it out; the box grows around its steps and lights up while a step is held over it. Connections that would cross the border are removed, and a notice says how many. **Add a step here** in the right-click menu over a box, and **+** on a step inside it, add the new step to the box. Right-click a step, or several selected steps, for **Wrap in try / catch** (`Ctrl+G`) and **Move out of the box**. Deleting a box deletes the steps inside it.

---

## Agent Nodes

```json
{
  "connection": "main",
  "model": "",
  "instructions": "Check the orders in the input and refund the duplicates.",
  "tools": [
    { "kind": "Job", "name": "refund", "id": "0193a0b0-0000-7000-8000-000000000002" },
    { "kind": "Workflow", "name": "lookup", "id": "0193a0b0-0000-7000-8000-000000000003" },
    { "kind": "Mcp", "name": "crm", "url": "https://mcp.example.com", "mcpTools": ["find_customer"], "headers": { "Authorization": "{{secret:crm}}" } }
  ],
  "maxTurns": 10,
  "maxTokens": 100000,
  "approveTools": ["refund"]
}
```

The configuration is checked when the workflow is saved. The instructions take no expressions: what earlier steps produced goes into the step's **Input**, which is evaluated once, when the node starts, and given to the model as data. `approveTools` names the tools whose calls wait for a decision; without it every call waits except searches of a knowledge base (they only read), `[]` lets every call run, and `["*"]` makes every call wait, searches too. A setting that is `null` or left out takes its default (`maxTurns` 10, `maxTokens` 100000, `maxOutputTokens` 4096; in `memory`, `maxMessages` 20 and `ttlDays` 30). A tool's `kind` is `Job`, `Workflow`, `Mcp` or `KnowledgeBase`, or its number 0 to 3; it is saved as the name. A `connection`, or the `knowledgeBase` of a tool, that the project does not have is refused when the workflow is saved. On an update only new and changed steps are checked, so a connection removed later does not stop other edits; such a step fails when it runs.

- A tool `{ "kind": "KnowledgeBase", "name": "search_faq", "knowledgeBase": "faq", "topK": 5 }` lets the model search a knowledge base of the project by meaning; `knowledgeBase` is its name (case ignored) or id, `topK` the passages a search returns, 1 to 20.
- A workflow tool may be any active workflow of the project that the step's author added as a tool. **Expose as Tool** does not limit it: that setting is about AI clients outside workflows.
- The limits count model calls and tokens. When the model call that used up `maxTurns` or `maxTokens` asks for tool calls, none of them is run, since the model could not be told their results: the step fails with the limit it reached.
- `memory` (`{ "keyField": "sessionId", "maxMessages": 20, "ttlDays": 30 }`) makes the agent remember earlier runs: the question (the input) and the answer of every run that completed are kept for `ttlDays`, by the value of the input field `keyField`, and the last `maxMessages` of them are given to the model, oldest first, before the input of the run. Every Agent step has a memory of its own, even with the same key in the same workflow; messages kept before steps were told apart are seen by every Agent step of the workflow until they expire. Test runs from the editor neither read nor change the memory.

- The engine starts the node; the agent service (one instance at a time per node) runs it. Every model call and every tool call is stored as a step run of the node, with its index + 1 as its iteration, before the next one is made, so a restart goes on from the last one.
- A job tool starts an occurrence of the job. The model's arguments (a JSON object, never evaluated) are merged into the job's data like a step's input: objects are merged, everything else is replaced. They may add fields, but may change a field the job's data has only when the tool's `inputSchema` names it under `properties`; a call that would change another one is not run, so the model cannot, for example, send an HTTP job to another address. The occurrence is not a step of the run; when it ends the agent goes on. A workflow tool starts a run of the workflow (a child run, ended with the node's run) with the arguments as its input. A call started again finds what it started.
- A call that waits for a decision stays until someone with the permission to trigger workflows decides: `POST /api/v1/workflows/agents/decisions` `{ stepRunId, index, approve }`. A call is decided once.
- When the agent answers, the node takes `success` and `steps.<key>.result` is `{ text }` (with `json` when the answer is JSON). When it fails, it takes `error`. A failure that may pass (the provider is down) is tried again later, up to 5 times.
- The run detail shows, on the step run of the node, `agent: { stepRunId, iterations: [{ index, kind, status, model, text, toolCalls, toolName, arguments, result, decidedBy, inputTokens, outputTokens }], awaitingApproval: [index], tokens }`.

**Knowledge base tool.** A tool of kind `KnowledgeBase` lets the model search a [knowledge base](./knowledge-bases) of the project with a query and get the closest passages:

```json
{ "kind": "KnowledgeBase", "name": "handbook", "knowledgeBase": "Employee handbook", "topK": 5, "description": "Search the HR handbook." }
```

`knowledgeBase` is the name or id of the knowledge base, `topK` how many passages a search returns (default 5), `description` what the model is told the tool does. A search only reads, so without `approveTools` it runs without a decision; it waits only when its name is in `approveTools` (or `approveTools` is `["*"]`).

**Conversation memory.** With `memory`, the agent remembers earlier runs of the same conversation:

```json
{ "memory": { "keyField": "session", "maxMessages": 20, "ttlDays": 30 } }
```

- `keyField` names a field of the step's input (dotted paths work) whose value identifies the conversation, such as a session or user id. Runs of the same workflow with the same value share their history; a run without the field remembers nothing.
- Before the input, the model is given the last `maxMessages` (2 to 100) questions and answers of that conversation. A run stores its input and answer when it completes, with the project's secret values masked.
- Messages are kept `ttlDays` (1 to 365) days.

A [chat trigger](./forms-and-chat) puts the visitor's conversation id into the input (`session` by default), which is what `keyField` reads.


In the builder, **Agent** is under *Actions*. Its panel picks the AI connection (from AI Connections) and the model (the connection's default, or one of its models), takes the instructions as fixed text and the input like a Task's, and lists the tools: a job (picked from the jobs), a workflow (picked from the workflows) or an MCP server (its address, the tools the agent may use and headers, where a value may be a secret reference). Each tool has a name and **Ask before a call**. **Decisions** chooses between every call waiting for a decision except knowledge base searches (no `approveTools`, the default) and only the marked tools; the panel says so when no call would wait. **Limits** sets the turns, the tokens in all and per answer. A knowledge base tool picks the knowledge base and **Results per search**. **Remember the conversation** turns memory on, with the conversation key, how many messages to remember and how many days to keep them. MCP servers are called only when the API allows them (`FulowConfig:Agents:AllowedMcpServers`). The panel offers those addresses to pick from (`GET /api/v1/workflows/agents/mcp-servers`, Update permission; an entry with a user name, a query or a fragment is left out, since those may carry a key), and **Another address…** for one that is typed, with a note that it is not allowed yet. Without any allowed server the address is typed.

On the run page the card shows the tokens used and **Awaiting decision** while a call waits. Selecting the step shows the agent as a conversation: the tools it started with, every model turn with its text, the calls it asked for and its tokens, and every tool call with its arguments, result, status and who decided it. Users with the Trigger permission approve or refuse a waiting call there; a refused call is not run and the model is told so.

**Expose as Tool** is in the builder's settings, with a note on what it allows.

---

## Inline Tasks

A Task step either runs a job made beforehand (**Existing job**) or defines its own (**Inline task**): it picks a worker and a job type in the step, and the step's input is all of the job's data.

```json
{
  "key": "send_mail",
  "nodeType": 0,
  "config": { "inline": { "workerId": "email-worker", "jobType": "SendEmail" } },
  "input": { "to": "{{ input.email }}", "subject": "Your report" }
}
```

- Saving the workflow makes the job behind the step (and `config.inline.routingPattern`, from the worker). The job belongs to the workflow and the step: it is inactive, never scheduled on its own, hidden from the job list (filter **Workflow steps → Only jobs of inline steps**, or the list query's `ownedByWorkflow: true`), and cannot be edited, deleted or switched on from the job pages.
- Each version keeps the step's worker, job type and input, and a run uses those of its version, so publishing a change does not change runs already started. Publishing checks that the worker is known and has the job type.
- A job no definition, draft or version refers to any more is deleted. Deleting the workflow deletes its jobs.
- **Promote to standalone job** (right-click the step) makes the job a job of its own: its data becomes the fixed part of the step input, and the step then runs it as an existing job (in the draft, when there is one, otherwise as a new published version). `POST /api/v1/workflows/workflow/steps/promote` `{ workflowId, stepId, jobName? }` answers the job's id.
- **Convert to inline task** does the opposite in the builder: the job's worker, job type and data move into the step; the job itself stays.
- **Script** tasks take code in the step itself, in Python, JavaScript, TypeScript, Go, Rust, C#, Java, Groovy, Ruby, PHP, Perl, Lua, R, Julia, Elixir, PowerShell, Nushell, Bash, sh or as an Ansible playbook; see the [Script worker](https://github.com/Milvasoft/fulow/blob/master/src/Workers/ScriptWorker/README.md). The button under the code opens it over the whole window, with **Test step** and the result beside it.
- Importers (Kestra, n8n and the others) make a job that only one step of a workflow runs into an inline step. MCP `create_workflow` and `update_workflow` take `config.inline` the same way.

---

## Transform Nodes

A Transform maps what earlier steps returned to a new result without a job. It reads the same document as expressions do: `input`, `run` and `steps.<key>.{status,error,result}` of the steps before it. Its result is `steps.<key>.result` for later steps.

```json
{ "mode": "jsonata", "expression": "steps.load.result.items[price > 10].{ \"id\": id, \"total\": price * qty }" }
```

The simple modes need no JSONata; the server turns them into an expression:

| Mode | Configuration | Result |
|------|---------------|--------|
| `filter` | `source`, `match` (`all`/`any`), `conditions: [{ field, operator, value }]` with `eq`, `ne`, `gt`, `gte`, `lt`, `lte`, `contains`, `startsWith`, `exists`, `notExists` | the items that match, always a list |
| `map` | `source`, `fields: [{ name, path }]` | one object per item |
| `aggregate` | `source`, `groupBy` (optional), `aggregations: [{ name, function, field }]` with `count`, `sum`, `avg`, `min`, `max`, `first`, `last`, `list`, `distinct` | one object, or one per group |

`source`, `field`, `path` and `groupBy` are dotted paths (`steps.load.result.items`, `customer.id`); an empty `source` or `$` means the whole document. Values are compared as given, never evaluated.

Aggregate puts the group in a column named after the last part of `groupBy` (`city` for `address.city`), so no aggregation may have that name. Items without the group field, or with `null` in it, make one more group whose value is `null`. Every aggregation is in every row, also over no values: `count` and `sum` are `0`, `list` and `distinct` `[]`, `avg`, `min`, `max`, `first` and `last` `null`.

- The node takes `success` with its result, or `error` when the expression fails. It is evaluated once per run.
- Numbers in the document are read as JSONata reads them; an integer too large for 64 bits (a step result such as `1e30` written out in digits) is read as a floating-point number.
- Limits: the expression up to 16 KB, the document it reads up to 4 MB, the result up to 1 MB, 2 seconds and a nesting depth of 200.
- The configuration and the expression are checked when the workflow is saved. **Test with sample input** in the builder runs it on the server against the data of the last run: `POST /api/v1/workflows/transforms/preview` `{ config, sample }` answers `{ expression, result, error, durationMs }`.

---

## File Nodes

A File node (`nodeType` 40) turns a file into rows that later steps can use, or rows into a file, without a worker.

**Read** takes a file and returns its rows, each an object named by its columns:

```json
{ "operation": "read", "file": "{{ steps.download.result.ref }}", "format": "auto", "sheet": "Orders", "hasHeader": true, "maxRows": 1000 }
```

- `file` is a file ref (`fulow://...`): an upload, or a file another step wrote. It can also be the content itself, such as the CSV or JSON body an HTTP step returned.
- `format` is `auto` (from the file name, else the content), `csv`, `xlsx` or `json`. Old `.xls` files are refused; save them as `.xlsx` or CSV.
- CSV: the separator (`,` `;` tab `|`) is found from the first line read (after `skipRows`) unless `delimiter` is set. UTF-8 and the Windows-1254 files Excel saves in Turkish are both read. `skipRows` skips lines above the table.
- Excel: `sheet` is a sheet name or number; the first sheet by default. Dates become `2026-12-11`, numbers stay numbers.
- With `inferTypes` (on by default), `12.5` and `true` become a number and a boolean; `007` and phone numbers stay text.
- The result is `{ file, format, sheet, sheets, columns, rowCount, totalRows, truncated, rows }`. Later steps read `steps.<key>.result.rows`; a ForEach can run a workflow per row and a Transform can filter or sum them.
- Limits: files up to 20 MB, up to `maxRows` rows (at most 10,000), and a result of about 900 KB so that expressions can still read it. When rows are left out, `truncated` is `true` and `totalRows` says how many there were.

**Write** takes rows and saves a new file with the run:

```json
{ "operation": "write", "rows": "{{ steps.read.result.rows }}", "format": "xlsx", "fileName": "orders-{{ input.day }}.xlsx", "columns": ["id", "qty", "total"], "sheet": "Orders" }
```

- `rows` is a list of objects (a column per property) or of lists. `columns` chooses and orders the columns, in CSV, Excel and JSON alike; every property is written when it is empty.
- `format` is `csv` (UTF-8 with a BOM, so Excel opens it correctly), `xlsx` (a bold, frozen header row) or `json` (indented UTF-8; Turkish letters and `+` are written as they are).
- `fileName` gets the format's extension: `report.v2` becomes `report.v2.csv`. A name that already ends in `.csv`, `.xlsx` or `.json` has it replaced by the format's.
- Excel: `sheet` is at most 31 characters and cannot hold `/ \ : [ ] ? *` or start or end with `'`; a cell holds at most 32,767 characters. Other values fail the node with a message that names them (write CSV or JSON for longer text).
- Text cells that start with `=`, `+`, `-`, `@`, a tab or a carriage return could run as formulas when the file is opened in a spreadsheet. In CSV they are written with a leading `'` (`=SUM(A1)` becomes `'=SUM(A1)`); in Excel they are text cells marked with Excel's quote prefix and keep their value. Numbers are not changed, and JSON is written as it is.
- The result is `{ ref, name, size, format, contentType, rowCount, columns }`: pass `steps.<key>.result.ref` to an e-mail attachment (`Attachments: [{ "File": "{{ steps.<key>.result.ref }}" }]` of the e-mail worker), a job that takes a file, or a later Read. Examples: `docs/examples/workflows`. The file appears under the run's files and expires like other run files.
- Up to 100,000 rows. If the engine cannot save the pass that ran a write, the node runs again and a second copy of the file is stored.

Both take `success`, or `error` when the file is missing, cannot be read or cannot be saved. The configuration is checked when the workflow is saved; expressions in it are evaluated when the node starts.

---

## KV Nodes

A KV node (`nodeType` 30, **KV store** in the builder) works on a value of the project's key/value store inside the engine: a counter, a watermark, something to remember between runs.

```json
{ "operation": "increment", "namespace": "orders", "key": "processed-{{ input.day }}", "by": 1, "ttlSeconds": 86400 }
```

| Field | Meaning |
|-------|---------|
| `operation` | `get`, `set`, `increment`, `decrement`, `multiply`, `divide` or `delete` |
| `key`, `namespace` | The entry. `namespace` is `default` when empty. |
| `value` | What a `set` writes. |
| `by` | The amount of `increment`, `decrement`, `multiply` and `divide`. Default 1; a divide by 0 is refused. |
| `ttlSeconds` | Seconds until the entry expires, for `set` and the arithmetic operations. |
| `expectedVersion` | `set` and `delete` only at this version; 0 for only when the key does not exist. |
| `failIfMissing` | A `get` of a missing key fails the node instead of returning `exists: false`. |

Every text may hold expressions. The result is `{ exists, namespace, key, value, version }`, so later steps read `steps.<key>.result.value`. A version conflict, or a missing key with `failIfMissing`, takes `error`. If the engine cannot save the pass that ran the node, the node runs again, so an arithmetic operation may apply twice after such a failure.

---

## Knowledge Nodes

A Knowledge node (`nodeType` 50, **Knowledge base** in the builder's AI section) adds a document to a [knowledge base](./knowledge-bases), searches one by meaning, or removes documents.

```json
{ "operation": "search", "knowledgeBase": "Employee handbook", "query": "{{ input.message }}", "topK": 5, "minScore": 0.3 }
```

| Operation | Configuration | Result |
|-----------|---------------|--------|
| `add` | `documentName`, `text` or `file` (a `fulow://` file ref), `replace` (default `true`: documents with the same name are removed once the new one is stored) | `{ documentId, documentName, chunks, characters }`, once the document is searchable |
| `search` | `query`, `topK` (1 to 50, default 5), `minScore` (0 to 1) | `{ query, results: [{ documentName, chunkIndex, text, score }], context }` |
| `delete` | `documentName` | `{ deleted }` |

- `knowledgeBase` is the name or id of a knowledge base of the project. One the project does not have is refused when the workflow is saved, unless it is an expression. Every text may hold expressions; an object or list (rows of a file, for example) is stored as its JSON. An `add` stores at most 5 000 000 characters.
- `context` of a search is the texts of the results one after another, each under its document name, ready to put into an Agent's input.
- The node takes `success`, or `error` when it fails. A failure that may pass (the embedding provider is down) is tried again, up to 5 times.

---

## Database Steps

**Database** in the add-step panel (under *Data*) adds an inline Task that runs `SqlExecutionJob` of the [SQL worker](15-sql-worker.md) on PostgreSQL, SQL Server or MySQL: insert, update or delete rows, read a value or a table. The step starts with an `INSERT` whose values come from the step's input as parameters; write values as `@name` parameters, never into the SQL text.

*Connection from* picks where the database is:

- **Worker connection.** One of the connections in the worker's settings, by name. Use it for read-only connections and row limits per connection.
- **Secret.** A project secret whose value is the whole connection string, with the database type. The **+** next to the list adds the secret right there. The step keeps only the reference, `{{secret:orders-db}}`; the value goes to the worker when the step runs.

The card shows the connection and the statement, for example `orders-db · INSERT`. The step's output is the worker's result: `affectedRows`, `value` or `data` with `rowCount`.

## Web Scraping

**Web scrape** in the add-step panel (under *Core*) adds an inline Task that runs `WebScrapeJob` of the [HTTP worker](14-http-worker.md). It reads a web page into JSON: values by CSS selector, lists of repeating elements such as product cards, next pages and the page's metadata.

```json
{
  "Url": "https://shop.example.com/laptops",
  "Render": "Auto",
  "Fields": { "title": "h1" },
  "Items": { "Selector": ".product", "Fields": { "name": "h2", "price": { "selector": ".price", "type": "Number" }, "url": "a @href" }, "Limit": 200 },
  "Pagination": { "NextSelector": "a[rel=next]", "MaxPages": 5 },
  "RequiredFields": ["items"],
  "IncludeMetadata": true
}
```

- A field is a selector (`"a @href"` reads an attribute) or an object with `selector`, `attribute`, `all`, `type` (`String`, `Number`, `Url`, `Exists`, `Html`) and `regex`.
- `Render`: `Http` (a plain request), `Browser` (a headless Chrome runs the page's JavaScript first) or `Auto` (default: a plain request, and the browser when required data is missing and a browser is configured with `HttpWorker:Browser:Endpoint`). Every request of the browser is checked against the worker's `HttpWorker:Security` settings.
- `RequiredFields` fails the step when a field (or `items`) comes back empty, so a changed site shows up as a failure.
- The result has `url`, `finalUrl`, `status`, `renderedWith`, `fields`, with items `items` and `itemCount`, and with pagination `pages`; later steps read `steps.<key>.result.items`. `metadata`, `text` and `html` are added when asked for (`IncludeMetadata`, on by default, `IncludeText`, `IncludeHtml`).

---

## Expressions

Expressions read the results of earlier steps in a step's input and configuration. The API evaluates one against sample data:

```http
POST /api/v1/workflows/expressions/preview
Content-Type: application/json

{
  "template": "Order {{ input.id }}: {{ sum(steps.fetch.result.items[*].price) }}",
  "context": {
    "input": { "id": 7 },
    "steps": { "fetch": { "result": { "items": [ { "price": 10 }, { "price": 5 } ] }, "status": "Completed" } }
  }
}
```

The answer has `value`, `type` (`string`, `number`, `boolean`, `object`, `array`, `null`) and `error`. A template that is exactly one `{{ … }}` keeps the value's JSON type; otherwise the results are put into the text.

| Part | Available |
|------|-----------|
| Roots | `input`, `steps.<key>.result`, `steps.<key>.status`, `steps.<key>.error`, `run.id`, `run.startedAt`, `item`, `index` |
| Paths | `.name`, `["name"]`, `[0]`, `[-1]`, `[*]`, `[?(expression)]` |
| Operators | `== != > >= < <=`, `&&`, `\|\|`, `!`, `+ - * / %`, `??`, `condition ? a : b` |
| Text | `length`, `lower`, `upper`, `trim`, `replace`, `split`, `join`, `contains`, `startsWith`, `endsWith`, `substring` |
| Lists and objects | `length`, `first`, `last`, `contains`, `map`, `filter`, `sum`, `min`, `max`, `avg`, `sort`, `unique`, `keys`, `values` |
| Conversion | `toJson`, `fromJson`, `toNumber`, `toString`, `default`, `base64`, `sha256` |
| Time and ids | `now`, `formatDate`, `addSeconds`, `uuid` |

- Inside `map(list, …)`, `filter(list, …)` and `[?(…)]`, `item` and `index` are the current element and its position.
- After `[*]` and `[?(…)]`, the rest of the path applies to each element, and elements without it are left out. Use `first(…)` or parentheses to work with the list itself.
- A missing property or list element is `null`. Property names match exactly first, then ignoring case.
- Conditions need `true`, `false` or `null` (which counts as false). `==` is case-sensitive and does not convert types.
- `default(a, b)` replaces `null` and empty text; `a ?? b` replaces only `null`.
- Dates are ISO 8601 and are handled in UTC; `formatDate` takes a .NET format.
- `{{secret:name}}` is not an expression and stays as it is. A result that contains a secret reference the template does not have is an error.
- Limits: 10 000 evaluation steps, a result of 1 MB, a template of 64 KB, 100 levels of nesting.

---

## Execution Engine

The Workflow Engine runs as a **background service** inside the Fulow API. It is woken when something happens to a run and also polls at `FulowConfig:WorkflowEngine:PollingIntervalSeconds`. Two more services run the nodes that call a model: the agent service runs the Agent nodes (see [Agent Nodes](#agent-nodes)) and the knowledge service the Knowledge nodes (see [Knowledge Nodes](#knowledge-nodes)); all follow `FulowConfig:WorkflowEngine:Enabled`.

When the engine of an instance leaves work for an agent or knowledge node, it wakes that service of the same instance at once, so a hand-off does not wait for the service's poll. Services of other instances still find the work when they poll. A signal for a run whose evaluation is already due also wakes the engine instead of waiting for its next poll.

### Execution Loop

Every API instance runs the engine, and they share the work. A run is looked at when something happens to it: a step finished, the run was triggered, a timer of the run is due (a Delay node, a retry, a timeout, a deadline). The run is then marked with `nextEvaluationAt`, and an instance claims it.

```
On a signal, or every PollingIntervalSeconds (5):
  1. Check cron-scheduled workflows → trigger due ones (a slot is claimed in the database, so it fires once)
  2. Claim up to BatchSize (100) marked runs with FOR UPDATE SKIP LOCKED, for ClaimSeconds (60)
  3. For each run:
     a. Apply the overlap policy, the timeout, retry-after reruns, step retries and the failure strategy
     b. Evaluate virtual nodes (Condition, Switch, Merge, Delay) in dependency order; their outcomes are recorded and not evaluated again.
        Waiting nodes start to wait (their correlation, approval text, input or items are evaluated once), SubWorkflow and ForEach start their runs,
        and Agent and Knowledge nodes are left to their services (a Knowledge node's configuration is evaluated here)
     c. Skip steps that can no longer run; find Task steps whose dependencies are all satisfied
  4. Evaluate the input of the ready steps and build their job data
  5. In one transaction, only for the runs this instance still holds: save runs, steps, step runs and logs
  6. Publish the ready steps, then give the runs back with the time they are due again
Every SweepIntervalSeconds (30):
  Mark runs nobody looked at for that long, and runs whose claim expired
```

A run is never worked on by two instances at once. An instance that stops gives its runs back, or they come back when its claim expires. A step that was saved as dispatched but not published, because the instance stopped in between, is published by the next instance that takes the run. Only when an instance dies after publishing a step and before recording it can a step be published twice; the worker skips an attempt it already finished.

Each step and node of a run has a step run (`WorkflowStepRuns`): status, port, attempt, times, error and the occurrence of a Task step. Clients get `WorkflowRunUpdated` over SignalR (`/hubs/jobs`) for every change: `{ runId, workflowId, status, stepKey, stepStatus }`, where `stepKey` is null for a change of the run itself. A connection gets the runs of its project; `SubscribeToWorkflowRun(runId)` and `UnsubscribeFromWorkflowRun(runId)` follow one run.

### Large Outputs

A node's output (an event payload, an answer, the results of a Sub-workflow or ForEach) larger than 256 KB is kept in the payload store instead of its step run, which then holds a reference (`db:<id>`). So is a node's stored input over 256 KB, such as the inputs of the items of a ForEach. Expressions, the run page and the API read it as if it were in the step run. The store is a table in the database, and its rows are deleted with their run.

### Step Lifecycle

```
Pending → (dependencies satisfied) → Delayed (if delay > 0)
                                    → Running (dispatched to worker)
                                    → Completed | Failed | Skipped | Cancelled
Failed with retries left → Pending, or Delayed (backoff) → Running
Failed with retry-after → Delayed (until the requested time) → Running
```

### Run Status Transitions

| Status | Meaning |
|--------|---------|
| `Pending` | Run created, engine has not processed it yet. A run triggered for later stays here until its scheduled time. |
| `Running` | At least one step is active |
| `Completed` | Every step that ran completed. Steps on branches that were not taken are skipped and do not change this. |
| `PartiallyCompleted` | A step failed while at least one succeeded (Continue on Failure), a failure was handled by an `error` edge, or steps were skipped because a step they depend on failed |
| `Failed` | A step failed with Stop on First Failure; or, with Continue on Failure, steps failed and none succeeded; or the remaining steps can never run |
| `Cancelled` | Run was cancelled manually or due to a timeout, or the run whose step started it ended |

When a run is cancelled, its waiting nodes (WaitForEvent, Approval, SubWorkflow, ForEach, Delay) end as `Cancelled` with it: events no longer reach them, and their approvals leave the approval list and can no longer be answered. A run started by a SubWorkflow or ForEach step that is cancelled on its own fails that step, or that item, like a failed run does.

### Zombie Detection

Task steps that are `Running` and have not received a heartbeat within their `ZombieTimeoutMinutes` threshold are detected and marked as zombie/failed, preventing runs from getting stuck indefinitely. A dispatched step that no worker has picked up is measured from its dispatch time, not from when the run was created, so long waits before dispatch (a scheduled run, slow upstream steps, a retry-after) don't count against it. `Pending` and `Delayed` steps are never treated as zombies.

### Retry at a Specific Time

Sometimes a step can't run now but you know when it can: an API quota resets at 11:00 UTC, a rate limit window ends, a partner system is down for planned maintenance. Retrying with backoff would just burn attempts. Instead the job throws a **retry-after** error carrying the time:

```csharp
// .NET
throw new RetryAfterException(DateTime.UtcNow.Date.AddHours(11), "YouTube upload quota used up");
```

```ts
// Node.js
import { RetryAfterError } from '@milvasoft/fulow-worker';

throw new RetryAfterError(new Date('2026-11-15T11:00:00Z'), 'YouTube upload quota used up');
```

Every SDK has it (Python `RetryAfterError`, Go `fulow.RetryAfter(...)`, Java and PHP `RetryAfterException`, Rust `JobError::retry_after(...)`, Ruby `Fulow::RetryAfterError`); see [Workers in Other Languages](26-other-language-workers.md#how-a-job-ends).

What happens:

1. The worker doesn't retry the job itself and doesn't send it to the dead letter queue. It reports the occurrence as **Failed** with the requested time.
2. The engine puts the step in **Delayed** until that time, then dispatches it again. A time that has already passed dispatches it right away. Other steps and the run carry on as usual; the run stays `Running`.
3. These reruns are counted apart from **Max Step Retries**, and they don't count towards the job's auto-disable threshold or raise a failure alert. **Max Retry-After** (default 10) caps them per step and run; once it is used up, the step's failure is handled like any other failure.

The workflow's **Timeout** still applies while a step waits, so leave room for the longest wait you expect.

In a standalone job (not a workflow step) a retry-after error ends the occurrence as Failed with no retry.

---

## Triggering Workflows

### Manual Trigger

Workflows can be triggered from the Fulow Portal (the **Trigger** button on the Workflows list or detail page) or via the API:

```http
POST /api/v1/workflows/workflow/trigger
Content-Type: application/json

{
  "workflowId": "0195f0c2-...",
  "reason": "Publish post 42",
  "input": { "postId": 42 },
  "stepJobData": { "<stepId>": "{\"postId\": 42}" }
}
```

`input` is the [run input](#run-input). `stepJobData` is optional: per-step job data for this run, merged on top of the job's and the step's own data. It is applied after the step's input. Each value must be a JSON object; anything else is rejected, and fails the step if an older run still holds it.

### Scheduled Run (Once, at a Given Time)

Add `executeAt` (UTC) to start the run once at that time instead of right away. This is what you want for "publish this post at 18:00", with no extra one-time job in between. In the portal, pick a time under **Run At** in the Run Workflow dialog; it is in your local time. Over the API:

```http
POST /api/v1/workflows/workflow/trigger

{
  "workflowId": "0195f0c2-...",
  "reason": "Publish post 42",
  "executeAt": "2026-11-15T18:00:00Z",
  "stepJobData": { "<stepId>": "{\"postId\": 42}" }
}
```

The response carries the run id and `scheduledAt`. Until its time the run stays `Pending`; the run list and run page show when it will start. Before it starts you can:

- **Move it:** **Reschedule** on the run page or in the workflow's run list, or over the API:
  ```http
  PUT /api/v1/workflows/workflow/run/schedule

  { "workflowRunId": "0195f0c3-...", "executeAt": "2026-11-15T20:00:00Z" }
  ```
  A run that has already started (or was never scheduled) can't be moved. A time in the past starts it right away.
- **Cancel it:** `POST /api/v1/workflows/workflow/cancel` with `{ "workflowRunId": "..." }`, the same as cancelling a running run. Its steps are marked Skipped.

`executeAt` more than 5 minutes in the past is rejected. Over MCP, `trigger_workflow` takes `executeAt` and `stepJobData`, and `reschedule_workflow_run` moves a scheduled run.

### Webhook

The workflow page manages its webhook triggers under **Webhook Triggers**: add, edit, disable, renew the address and delete. The address is shown once, with a `curl` example, when a trigger is added or renewed.


A webhook trigger starts a workflow with `POST /hooks/{token}`; the JSON body is the run's input. The token is the credential and decides the project. It is shown once, when the trigger is created or rotated; only its SHA-256 is stored.

| Request under `/api/v1/workflows/workflow` | Permission |
|--------------------------------------------|------------|
| `GET triggers?workflowId=` | Detail |
| `POST triggers` `{ workflowId, name, secretName, responseTimeoutSeconds, rateLimitPerMinute }`, returns `{ id, token, path }` | Update and Trigger |
| `PUT triggers` `{ triggerId, name, isEnabled, secretName, responseTimeoutSeconds, rateLimitPerMinute }`, each as `{ value, isUpdated }` | Update and Trigger |
| `POST triggers/rotate` `{ triggerId }`, returns `{ id, token, path }`. The old token stops working right away | Update and Trigger |
| `DELETE triggers?triggerId=` | Update |

**Signature.** With `secretName` (a database secret of the project) every request must be signed. Choosing, changing or removing the secret of a trigger also needs `SecretManagement.Update`, as for AI and connector connections:

- `X-Fulow-Timestamp`: Unix time in seconds, at most 5 minutes from now.
- `X-Fulow-Signature`: `sha256=` and the hex HMAC-SHA256 of `{timestamp}.{body}`.

A signed request is accepted once. One that started no run may be sent again.

**Answer.** `202` with `{ runId, status }`. With `responseTimeoutSeconds` (1 to 60) the request waits for the run: if it finishes in time the answer is `200` with `{ runId, status, results }`, where `results` has the results of the completed Task steps that no other step follows, by step key. `status` may be `Failed`.

| Status | Meaning |
|--------|---------|
| `400` | The body is not valid JSON. |
| `401` | The signature is missing or wrong, or the timestamp is too old. |
| `404` | Unknown or disabled token, or the project is archived. |
| `409` | The signed request was already accepted. |
| `413` | The body is larger than `FulowConfig:Webhooks:MaxBodyBytes` (256 KB). |
| `415` | The body is not `application/json`. |
| `422` | The run was not created: the input does not match the schema, the workflow is not active, or its overlap policy is Skip. |
| `429` | More than `rateLimitPerMinute` (60) requests of the trigger, or `FulowConfig:RateLimiting:WebhookPermitPerMinute` (600) of the client address, in a minute. Each API instance counts on its own. |
| `503` | The secret cannot be read. |

An empty body counts as `{}`. At most `FulowConfig:Webhooks:MaxWaitingRequests` (50) requests wait at a time; above it the answer is `202`. The API writes no tokens, bodies or signatures to its logs and traces. A reverse proxy writes the path, and so the token, to its access log: turn that off for `/hooks/`.

A webhook can also be set up for Meta (WhatsApp, Instagram, Facebook), Stripe or GitHub with **Sent by**: Fulow then checks that service's signature and starts one run per event. See [Service Webhooks](39-connectors.md#service-webhooks). Every call of a webhook raises its trigger's fire count.

### Trigger Kinds

A workflow can have several triggers. Each has a kind (`WorkflowTriggerKind`):

| Kind | Starts a run when |
|------|-------------------|
| `Webhook` (0) | A `POST /hooks/{token}` arrives (see above). |
| `Flow` (1) | A job or another workflow ended in one of the chosen states. Test runs start no flow triggers. |
| `Polling` (2) | An HTTP request, a job, or an action of an app run every few seconds finds something new; see [Connector Triggers](39-connectors.md#connector-triggers) for apps. |
| `Email` (3) | A mail arrived in an IMAP folder. |
| `Queue` (4) | A message arrived on RabbitMQ, Kafka, SQS, Service Bus, MQTT, NATS, Redis Streams or Google Pub/Sub. |
| `File` (5) | A file arrived on an SFTP server, or in an S3 compatible bucket, an Azure Blob container or a Google Cloud Storage bucket. |
| `Form` (6) | Someone sends a form. |
| `Chat` (7) | Someone writes in a chat. |
| `Endpoint` (8) | A request reaches an endpoint of the project. |
| `Database` (9) | A row was inserted, updated or deleted in a PostgreSQL table (logical replication). |
| `WebSocket` (10) | A WebSocket server sent a message. |

Queue, file, database and WebSocket triggers, their settings and what each needs are described in [Event Triggers](58-event-triggers.md).

**Form (6).** A public page anyone with its link fills in (`/f/{token}`); the answers are the input of the run. The page has a title, a description, a button text and a message shown after sending. See [Forms and Chat](./forms-and-chat).

**Chat (7).** A chat page (`/c/{token}`), and a script (`fulow-chat.js`) that embeds it in a site. Every message starts a run with the message in `message` and the visitor's conversation id in `session` (both field names can be changed); the reply is read from `text` of the last step's result, so an Agent with [memory](#agent-nodes) keyed on `session` can hold a conversation. See [Forms and Chat](./forms-and-chat).

**Endpoint (8).** The workflow is served as an HTTP endpoint of the project at `/api/v1/endpoints/{project}/{path}`, with its own method (`GET`, `POST`, `PUT`, `PATCH`, `DELETE`) and path; a segment in braces (`orders/{id}`) becomes a field of the input. With a secret, callers send its value as a bearer token. The run's result is the response. `/api/v1/endpoints/openapi.json` describes the endpoints of the project. See [Workflow Endpoints](./workflow-endpoints).

### Rerun

On the run page, **Run Again** reruns a finished run, and **Run again from here** in the panel of a selected step reruns it from that step. Both ask which version to use. A kept step links to the execution whose result it keeps.


`POST /api/v1/workflows/runs/rerun` (Trigger permission; MCP tool `rerun_workflow_run`) runs a finished run again as a new run with the same input and `stepJobData`.

| Field | Meaning |
|-------|---------|
| `runId` | The finished run. |
| `fromStepId` | Step to start again from. Completed and skipped steps keep their result unless they depend on this step or on one that did not complete (or skip). Without it every step runs. |
| `useOriginalVersion` | `true` uses the workflow version of the run, `false` the published one. Default: `true` with `fromStepId`, otherwise `false`. |
| `reason` | Trigger reason. |

This holds for every kind of step, not only jobs. A kept Approval keeps its answer and is not asked again, a WaitForEvent keeps the event it received, a SubWorkflow or ForEach keeps its runs and results (a ForEach with every item), and a Transform, KV, file, Condition, Switch, Merge or Delay keeps what it gave and the path it took. A step skipped because one before it failed is kept only if that one is kept too; once the failed one runs again, the skipped one is worked out again. With `useOriginalVersion: false`, a node whose configuration changed since the run, and a step turned on or off since, runs again with what follows it.

Kept steps are copied into the new run with their times, so a Delay after a kept step may already be over. Their `reusedFromOccurrenceId` is the occurrence that ran; the new run's `rerunOfRunId` is the run it repeats. The workflow must be active, the input must match the schema of the version that is used, and the overlap policy applies.

### Workflow List

The list shows the last 20 runs of each workflow as a strip, the newest on the right, the average duration of the completed ones among them, and when the workflow runs next: the earlier of its schedule and a run triggered for later. Schedules are looked up 30 days ahead.

### Cron Schedule

Set a **Cron Expression** on the workflow. The engine automatically triggers the workflow when the cron schedule fires:

```
0 0 9 * * *       → Every day at 09:00 in the workflow's time zone
0 */30 * * * *    → Every 30 minutes
0 0 0 * * MON     → Every Monday at midnight
```

> Uses the 6-field cron format (seconds included). See [Core Concepts — Cron Expressions](03-core-concepts.md#cron-expressions) for full reference.

---

## Starting from a Template

**Workflows → Start from a template** lists ready-made workflows: checks with an alert, reports by e-mail, forms with an approval, AI agents, calls to apps. The chips on a card say what to set up first.

**Use template** creates the workflow paused and opens it in the builder. It picks the online worker for each job, the project's connection for each app and its AI connection. Where the project has none, the step keeps a placeholder and the builder asks for one. A template with a form or a chat page creates that trigger too.

`GET /api/v1/workflows/templates` returns the same list; `workflow` in each item is a body for `POST /api/v1/workflows/workflow`.

---

## Building a Workflow (Step-by-Step)

### 1. Open the Builder

Navigate to **Workflows** → click **Create Workflow**, or open an existing workflow and click **Edit**. The visual builder is the only editor; links to the older form editor (`/workflows/new`, `/workflows/<id>/edit`) open it too.

### 2. Configure Workflow Settings

Fill in the name, optional cron expression, and choose a failure strategy in **Settings**.

**Input Schema** describes the input a run starts with as a JSON Schema. Edit it field by field (name, type, description, required) or as JSON; keywords the field editor does not show are kept. A schema that is not a JSON object cannot be saved. The order of the fields is not stored.

### 3. Add Nodes

Click **Add step** in the toolbar (or press `Ctrl+K`) to open the add-step panel on the right of the canvas, **What happens next?**. It opens on its sections; search it, or open a section:

| Section | Steps |
|---------|-------|
| **AI** | Agent (see [Agent Nodes](#agent-nodes)), Knowledge base (see [Knowledge Nodes](#knowledge-nodes)) |
| **Action in an app** | Every connector of the catalog, such as Gmail, WhatsApp, Google Calendar or Notion (see [Apps in the Workflow Builder](39-connectors.md#apps-in-the-workflow-builder)) |
| **Data** | Transform, Read file, Write file, KV store |
| **Flow** | Condition, Switch, Merge, For each, For each (steps inside), Try / catch, Sub-workflow, Delay |
| **Core** | Task (an existing job), Inline task, Web scrape |
| **Human review** | Approval, Wait for event |

Click a step to add it, or drag it onto the canvas. The star beside a step adds it to **Favorites**, which stay at the top of the panel (kept in the browser). On the workflow's page, **Add a trigger** in the panel opens its triggers. `Escape` clears the search, goes back from a section, then closes the panel; `Enter` in the search adds the first match.

The **+** beside a node's output opens the same panel and connects the new node to that output. Right-click the canvas for **Add a step here**.

### 4. Connect Nodes

Drag from the output on the right of one node to the input on the left of another to create an edge. A Task has an `error` port for handling its failure, a Condition `true` and `false`, a Switch one per case and `default`.

A connection that would make a loop is refused while you draw it, and saving a workflow that has one tells you which steps it runs through.

Click an edge to change where it starts or ends, its port, or its **label**.

**Auto Layout** in the toolbar arranges the steps from left to right in the order they run, the steps inside each box within it. Undo brings the old arrangement back.

**Select several steps** by holding `Shift` and dragging a frame around them, by `Ctrl`+clicking them, or with `Ctrl+A`. Drag one of them to move them all. Copy (`Ctrl+C`), cut (`Ctrl+X`), paste (`Ctrl+V`), duplicate (`Ctrl+D`), turn off (`D`) and delete (`Delete`) work on all of them; the connections between copied steps are pasted with them, and a box is copied with the steps inside it. **Paste** in the canvas's right-click menu pastes where you clicked, into a box when you clicked in one. The copy stays while the editor is open, so it can be pasted into another workflow.

**Add a note here** in the canvas's right-click menu puts a note on the canvas. Double-click it, or press `Enter` while it is selected, to write; drag it to move it and drag its corner to resize it. Notes lie behind the steps, are stored with the workflow, also show on its page, and do not affect runs.

### 5. Configure Each Step

Click a node to open its panel. The middle column holds the parameters:

- **Step Name** and **Key**. The key of a new step follows its name until the step is saved. Renaming a key renames it in the expressions of the other steps.
- Task: the **Job**, its **Input**, a **Delay** and an optional **retry policy**. The input is edited field by field or as JSON.
- Condition: [rules](#condition-rules) on the fields of earlier steps, or an expression. Switch: an expression per case, exactly one `{{ … }}`; **Comparison** writes one for you. Renaming a case takes its connections along.
- An app step: the connection, the action and its inputs (see [Apps in the Workflow Builder](39-connectors.md#apps-in-the-workflow-builder)).
- Merge: when it goes on. Delay: how long, or until when.

The **Input** column shows what the Task steps before this one return, and the **Output** column what this step returns. Both have a schema, a table and a JSON view, and either can be collapsed. Values come from the workflow's last finished run, which is named above them; a step that returned nothing in it has no values.

Drag a field from the schema or table into any text that may hold expressions to insert `steps.<key>.result.<field>`. Dropped beside the input fields it becomes a new one. The other text boxes of a step's settings take a dropped field too, such as the forms built from a worker's or an app's schema, the KV, File and Knowledge settings and an agent's inputs: it goes in at the caret of the box being edited, otherwise at its end, as `{{ steps.<key>.result.<field> }}`. A Transform's expression and source take the bare path `steps.<key>.result.<field>`. Boxes that take no expression, such as the step's name and key, an agent's instructions or a condition's value, are not drop targets; a box lights up while a field is held over it. With the keyboard, press `Ctrl+Space` in such a text, or use the button in its corner, and pick the field from the list; it also offers each step's `status` and `error`, and the fields of the [run input](#run-input) from the input schema.

Under a text, its expressions are previewed while you type, evaluated by the API with the data of the last run. A server without the preview endpoint is named as such.

A workflow that cannot be saved names the step and opens it.

### 6. Save

A new workflow is created with **Save**. An existing one is saved with **Save draft** (`Ctrl+S`): new runs keep the published version, and the toolbar shows **Draft**. **Publish** saves what is unsaved, shows what changes against the published version, and publishes it on confirmation; **Discard draft** throws the draft away. Settings such as the schedule take effect when they are saved (see [Draft and Publish](#draft-and-publish)).

Until then the toolbar shows **Unsaved changes**, and leaving the page asks first. Every edit can be undone and redone, including moving nodes, changes in the panels and workflow settings.

| Shortcut | Action |
|----------|--------|
| `Ctrl+S` | Save, as a draft for an existing workflow |
| `Ctrl+Z` | Undo |
| `Ctrl+Shift+Z` or `Ctrl+Y` | Redo |
| `Ctrl+K` | Open the add-step panel |
| `Ctrl+Shift+K` | Open the command palette (in the builder `Ctrl+K` adds a step; see [Keyboard Shortcuts](./keyboard-shortcuts)) |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | Copy, cut and paste the selected steps, with the connections between them |
| `Ctrl+D` | Duplicate the selected steps |
| `Ctrl+A` | Select every step and note |
| `Ctrl+G` | Wrap the selected steps in a try / catch box |
| `Shift` + drag | Select the steps in a frame |
| `Enter` | Write in the selected note |
| `Delete` or `Backspace` | Delete the selected steps, notes and edges |

On macOS use `Cmd` instead of `Ctrl`.

### YAML View

**YAML** at the top left of the canvas shows the workflow as YAML in the `fulow/v1` format of the [CLI](29-jobs-as-code.md); **Canvas** goes back. Both edit the same workflow, with one undo history:

- An edit on the canvas writes the YAML anew. What you type goes onto the canvas half a second after it reads as a workflow; until then the canvas keeps its last state, the lines with a problem are marked in the editor and listed under it, with their line numbers.
- Steps are matched by `key`, so a step keeps its id and its run history while you edit it. Jobs are named by their display name (`job: Load orders`), as in a file exported by `fulow export`; a name the editor does not know yet is looked up.
- Besides the CLI's fields, a step has `type` with every node type (`TryCatch`, `Transform`, `KvStore`, `FileData`, `Knowledge` too), `disabled: true`, and, for a box, `body` with its own `steps` and `edges`. Notes and **Expose as a tool** are not in the YAML and stay as they are.
- **Copy** puts the YAML on the clipboard, for a file in a repository and `fulow apply`.

### 7. Test

**Test** in the toolbar runs the workflow as it is in the editor; **Test step** in a step's panel or on its card runs one step. See [Test Runs](#test-runs).

---

## Test Runs

A test run runs the draft of a workflow from the editor, before it is published.

- **Test** (toolbar) runs the whole draft. **Test step** runs the step with the steps it depends on: the Task steps among them keep the result of their last completed run when they have one and run only when they have none, and the steps after it do not run.
- Unsaved changes are saved as a draft first; a new workflow is created first. When the input schema has fields, a dialog asks for the input of the test run, which must match the schema.
- The run carries a copy of the draft, so editing on does not change it. Published runs, schedules and triggers are not affected, and a test run starts no flow triggers.
- A banner follows the test until it ends and links to the run (**Open the run**). Its results become the sample data of the step panels, so a tested step's output and fields can be picked in the steps after it.
- A test run is a run of the workflow like others: it is in the run history, with the reason `Test run` or `Test of step <name>`, and `isTest: true` in the run list and detail.
- The API: `POST /api/v1/workflows/workflow/test` `{ workflowId, stepKey, input, pinnedOutputs }` (Trigger permission) answers the run id. Without `stepKey` the whole draft runs; a workflow without a draft runs its published definition.

### Pinned Outputs

A step's output can be pinned for test runs: a test does not run the step and the steps after it read the pinned output as its result. This saves calling a slow or costly job, or an outside service, again and again while the rest is built.

- In a step's panel, **Pinned output** in the Output column pins the output of the last run (**Pin last output**) or JSON you type; **Unpin** removes it. A pinned step shows **Pinned** on its card. Pins are kept in this browser, per workflow and step key, and are not part of the workflow: published runs never use them.
- A test sends the pins of the steps that are still there as `pinnedOutputs: { "<stepKey>": <JSON> }`, at most 256 KB each. A pinned Task is recorded as completed with that result; another node as completed through its usual port (`success`, `done`, `out`, `received`, `approved`). A Condition or a Switch cannot be pinned, nor the steps inside a box. The step a **Test step** tests always runs.

---

## Versioning

The definition has a `schemaVersion`; the current one is 2. A version 1 definition (data mappings, job data overrides, `@status`/`$.field` conditions) is upgraded when it is read, and stored in the new shape when the API starts. Data mappings and overrides appear as input; until that input is edited, the step keeps their rules: a value that cannot be found fails the step, a skipped source step is left out, and the override replaces top-level keys. Older workflow versions are upgraded the same way.

A save that changes the steps, the edges, the input schema, the notes, the failure strategy, the retry limits or the timeout creates a new version. The name, description and tags are labels, and the cron expression, time zone, overlap policy, concurrent run limit, deadline and schedule input decide when runs start, not what they do: changing them, or **Active**, applies right away without a version. Versions do not store them; older versions that do are compared and restored without them. Moving steps or notes on the canvas is saved and published too, but is no new version on its own: the layout is left out of the comparison, as it is of the diff. Older versions are stored as snapshots in `Workflow.Versions`. This allows you to:

- See when the DAG definition changed
- Compare what a historical run was executing against

A run executes the steps and edges of the workflow version that was current when it was triggered. Failure strategy, retry limits and timeout are read from the workflow as it is now, so changing them also affects runs in progress.

Steps and edges can be changed at any time. Runs that are pending or running, including one scheduled for later, keep their version.

### Draft and Publish

| Request (permission) | What it does |
|----------------------|--------------|
| `PUT /api/v1/workflows/workflow` with `publish: false` (Update) | Saves steps, edges, `inputSchema` and notes as a draft. A draft may be incomplete: only names, temp ids and cycles are checked. Other fields, such as the schedule, take effect right away. Without `publish`, or with `true`, the definition takes effect for new runs; a draft stays as it is. |
| `POST /api/v1/workflows/workflow/publish` `{ workflowId }` (Update) | Checks the draft like a save and makes it the published version. A draft that equals the published definition makes no version. |
| `DELETE /api/v1/workflows/workflow/draft?workflowId=` (Update) | Throws the draft away. |
| `POST /api/v1/workflows/workflow/restore` `{ workflowId, version }` (Update) | Copies the definition of an earlier version into the draft, replacing it. The name and schedule settings stay as they are. |
| `GET /api/v1/workflows/workflow/diff?workflowId=&from=&to=` (Detail) | Settings, steps and edges that differ. `from` and `to` are a version number, `published` (default of `from`) or `draft` (default of `to`). |

In the panel, **Compare** and **Restore** beside each version in the version history show what differs from the published version and copy that version into the draft.

The published version is the workflow's `version`. The draft is in the `draft` field of the workflow detail, and `hasDraft` of the list says whether there is one.

---

## Limitations

| Limitation | Detail |
|------------|--------|
| **No cycles** | The DAG must be acyclic. The builder refuses a connection that would make a loop, and the API rejects a definition that has one. |
| **Delay (seconds) of a step** | Only Task steps have it. Use a Delay node in front of other nodes. |
| **Result size** | Step results are stored in PostgreSQL as JSON. Node outputs and inputs over 256 KB go to the [payload store](#large-outputs); results of Task steps stay in their occurrence. Very large results (> a few MB) may impact performance. |
| **Nesting** | Runs started by SubWorkflow, ForEach and Agent steps can be nested 5 deep. A ForEach takes at most 1000 items. |
| **Test runs** | A test of one step reuses earlier results of Task steps only; other nodes before it run again, unless their output is pinned. |
| **Boxes** | The steps inside a ForEach or TryCatch box run jobs (no inline or app steps yet) and read only `input` and each other. In the CLI's YAML the steps of a box go under its `body`. |
| **App triggers** | A connector trigger starts at most 50 runs per check; connections whose token the worker fetches (client credentials, refresh token) cannot be polled. |

---

## Related Topics

- [Implementing Jobs](05-implementing-jobs.md) — Write jobs that return typed results for use in expressions
- [Core Concepts](03-core-concepts.md) — Job, Occurrence, Worker fundamentals
- [Reliability](08-reliability.md) — Retry, timeout, and zombie detection details
- [Configuration](06-configuration.md) — `WorkflowEngine` section for polling interval and enable/disable
- [Connectors](39-connectors.md) — App actions, sign-in connections, connector triggers and service webhooks
- [HTTP Worker](14-http-worker.md) — Runs app actions and web scraping
- [Files](47-files.md) — File refs that File and Knowledge nodes read and write
- [Knowledge Bases](./knowledge-bases) — Documents that Knowledge nodes and agents search
- [Forms and Chat](./forms-and-chat) — Public pages that start runs
- [Workflow Endpoints](./workflow-endpoints) — Workflows served as HTTP endpoints
