# Workflows

## Node types

| Type | Does | Runs a job |
|---|---|---|
| Task | Runs a job, or an inline task the workflow owns | yes |
| Condition | Routes through `true` or `false` | no |
| Switch | Routes through the first matching case or `default` | no |
| Merge | Joins branches: all, any, or a number | no |
| Delay | Waits seconds or until a date | no |
| WaitForEvent | Waits for an event (`send_workflow_event`) or a timeout | no |
| Approval | Waits for people to approve or reject | no |
| SubWorkflow | Runs another workflow and waits | no |
| ForEach | Runs the steps in its box (or a workflow) per list item, some at a time | no |
| TryCatch | Runs its box as one block; on failure goes on through `error` | no |
| Agent | A model that uses jobs, workflows and MCP tools until it answers | no |
| Transform | Reshapes earlier results (JSONata, Filter, Map, Aggregate) | no |
| File | Reads CSV/Excel/JSON into rows or writes rows to a file | no |
| KvStore | Reads, sets, calculates or deletes a key/value entry | no |
| Knowledge | Adds to, searches or deletes from a knowledge base | no |

Waiting nodes do not hold a worker.

## Edges and ports

- Normal edges leave `success`.
- A Condition has `true` and `false`; a Switch has one port per case plus `default`.
- An edge from the `error` port of a Task, SubWorkflow, ForEach or Agent handles its failure: the run goes on along it and does not fail because of that step.

## Settings that matter

- **Failure strategy:** `StopOnFirstFailure` (default) or `ContinueOnFailure` (independent branches go on; dependants are skipped).
- **Overlapping runs:** `Allow`, `Skip`, `Queue`.
- **Step policy:** retries with backoff, timeout, turning a step off.
- **Max step retries** on the workflow applies when a step has none of its own.

## Expressions

Inside `{{ ... }}` in step input and configuration:

- Roots: `input`, `steps.<key>.result`, `steps.<key>.status`, `steps.<key>.error`, `run.id`, `run.startedAt`, `item`, `index`.
- Paths: `.name`, `["name"]`, `[0]`, `[-1]`, `[*]`, `[?(expr)]`.
- Operators: `== != > >= < <=`, `&& || !`, `+ - * / %`, `??`, `a ? b : c`.
- Functions: text (`lower`, `upper`, `trim`, `replace`, `split`, `join`, `contains`, `substring`), lists (`length`, `first`, `last`, `map`, `filter`, `sum`, `min`, `max`, `avg`, `sort`, `unique`, `keys`, `values`), conversion (`toJson`, `fromJson`, `toNumber`, `toString`, `default`, `base64`, `sha256`), time (`now`, `formatDate`, `addSeconds`), `uuid`.
- A template that is exactly one `{{ }}` keeps the JSON type; otherwise the value is put into the text.
- `==` is case-sensitive and does not convert types. A missing property is `null`.
- `{{secret:name}}` is not an expression; it is filled in where the job runs.

## Inline tasks

A Task step without `jobId` and with `config.inline = { workerId, jobType }` and the full job data in its input. The workflow owns the hidden job. Use it for steps no other workflow needs; use an existing job when several workflows share it.

## Worked example

"Every weekday at 07:00 Istanbul time, fetch yesterday's orders; if there are more than 100, post a summary to Slack, otherwise do nothing."

1. `list_workers` → an HTTP worker with a request job type; a messaging worker with a Slack job type.
2. Steps:
   - `fetch` (Task, inline HTTP GET with `?date={{ formatDate(addSeconds(now(), -86400), 'yyyy-MM-dd') }}`)
   - `many` (Condition: `{{ length(steps.fetch.result.body.items) > 100 }}`)
   - `notify` (Task, inline Slack message using `{{ length(steps.fetch.result.body.items) }}`)
3. Edges: `fetch → many`, `many (true) → notify`.
4. Cron `0 0 7 * * MON-FRI`, time zone `Europe/Istanbul`.
5. `validate_workflow`, show the user the steps, then `create_workflow`.
