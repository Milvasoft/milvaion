# Breaking changes: workflow engine

## Definition version 2

- Steps have `key`, `config`, `input`. `nodeConfigJson`, `dataMappings` and `jobDataOverride` are gone from the API and the MCP tools. An update must send existing steps with their key; without it, it is rejected, so that a client of the old API cannot erase configuration and input.
- Stored definitions and versions are upgraded on read and written back when the API starts. There is no schema migration.
- `stepJobData` is applied after the step's input; it was applied before data mappings.
- A step's input is merged into the job's data object by object. An upgraded job data override still replaces top-level keys, until the step's input is edited.

What changes for upgraded workflows:

- **Conditions** are rewritten as expressions. A condition that is empty or cannot be read fails at that step; before, it took the `true` branch. Check them before upgrading. An ordering comparison with text that is not a number fails the step, with a missing value it is false; both were true before. A result that is not JSON fails a field check; it was ignored before. Numbers are read in the invariant culture.
- **Data mappings and job data overrides** are shown as input, but the step runs with the originals until its input is edited or it gets other parents. A mapping whose value cannot be found fails the step; it was skipped before. A source step that was skipped is still left out. A mapping without a step id reads from the parent steps; it read from any completed step of the run before. `*` passes the whole result; it passed nothing before. A mapping or override that cannot be read fails the step; it was dropped before. Once the input is edited, a missing value is `null`.
- A value that contains a secret reference (`{{secret:name}}`) fails the step. It was resolved before.
- Text with `{{` in a job data override stays literal.

## Run-time step data

- `stepJobData` that is not a JSON object is rejected by the trigger call. In a run created earlier it fails the step, and so does `stepJobData` for a job whose own data is not a JSON object. Both were dropped before.

## Continue on failure

- Steps that depend on a failed step, directly or through other steps, are skipped. They ran before. A Condition node that reads the failed step's status or error still runs.
- `MaxStepRetries` applies. It was ignored with this strategy before.

## Versions

- Steps and edges can be changed while runs are active; they keep their version. The update was rejected before.
- Changing the name, cron expression, time zone, overlap policy, concurrent run limit, deadline or schedule input no longer creates a version, and new versions do not store them. Restore and compare ignore them in older versions too, so restoring a version keeps the current name and schedule. Failure strategy, retry limits and timeout still create a version.

## Branches, ports and retries

- A branch that is not taken is skipped to its end. Before, only the steps on the port were skipped; a step after a skipped step ran, and a nested condition was evaluated.
- An edge with a port that its source does not have is rejected on save.
- A permanent job error is not retried by the engine. `MaxStepRetries` retried it before.
- A step that could not be published fails with "Failed to publish to the message broker" (it named RabbitMQ).
- Workers report a permanent failure with the prefix `[PERMANENT FAILURE]` in the exception of the occurrence.

## Scheduling

- A cron expression of a workflow follows the same daylight saving rules as a job's: a time that does not exist on a day is dropped, and one that occurs twice runs once. This matters only outside UTC, which is the default.

## Run detail and errors

- `stepRuns` of a run also has the nodes without a job (Condition, Switch, Merge, Delay), with `port` and without `occurrenceId`. `steps` and `edges` are those of the run's version; they were the current ones.
- `steps.<key>.error` in expressions is the message of the job's error, without the worker's prefix and the stack trace.
- The run input and `stepJobData` are masked in the API log.

## Engine instances

- Every API instance runs the engine; the workflow engine lock is gone. Runs are claimed in the database, so the engine needs PostgreSQL 9.5 or later (`SKIP LOCKED`), which every supported version has.
- A step finishing wakes its run at once. A change made directly in the database, without the API, is seen after at most `SweepIntervalSeconds` (30). Before, every run was looked at on every poll.
- Outcomes of Condition, Switch, Merge and Delay nodes are recorded and not evaluated again. A condition with `now()` keeps its first answer.
- New settings under `MilvaionConfig:WorkflowEngine`: `SweepIntervalSeconds` (30), `ClaimSeconds` (60), `BatchSize` (100).
- Runs started before the upgrade continue: they get their step runs on their first pass.

## New node types

- `nodeType` has new values: WaitForEvent (5), Approval (6), ForEach (7), SubWorkflow (8), Agent (9). A client that switches over the node types must handle them; their outcomes, ports and results are in the workflow documentation.
- Waiting nodes stay `Running` for as long as they wait, without an occurrence. A client that treated a running step without an occurrence as a node about to be evaluated has to look at `nodeType`.
- Steps of these types take an `input` (SubWorkflow, ForEach, Agent) or a `config`; an `input` sent for any other node type except Task is dropped, as before.

## Runs started by runs

- SubWorkflow, ForEach and Agent steps start runs of other workflows. These runs are ordinary runs of their workflow: they appear in its run list and in the run lists of the API (with `parentRunId`), count against its overlap policy and concurrent run limit, and raise its alerts. A client that counts runs per workflow counts them too.
- They end with the run that started them: cancelling a run, or its failing or timing out, cancels the runs its steps started.
- Runs can be nested 5 deep.

## Run outcome

- A run whose skipped steps were all on branches that were not taken (a Condition, a Switch, a port of a waiting node) ends `Completed`. It ended `PartiallyCompleted` before. `PartiallyCompleted` now means that a step failed while another succeeded, that an `error` edge handled a failure, or that steps were skipped because a step they depend on failed.

## Failed nodes

- A node whose failure ends the run (Stop on First Failure) is recorded as `Failed`, with its port `error`, its error, its result and its times. Before, a node that failed in the pass that ended the run was recorded as `Skipped`, without port, error or times.
- A failure handled by an `error` edge (Task, SubWorkflow, ForEach, Agent) does not fail the run, also when the failed step is a node.

## Large outputs and inputs

- Outputs and inputs of step runs over 256 KB are kept in the new `WorkflowPayloads` table; the step run holds `payloadRef` or `inputRef` (`db:<id>`) and an empty `output` or `input`. The API, the run page and expressions show them in full. A report or tool that reads `WorkflowStepRuns` directly has to follow the reference. Results of Task steps stay in their occurrence.

## Locks

- The engine, the status tracker, the zombie detector, the signal and the sweep take row locks with `FOR NO KEY UPDATE`, and several rows in the order of their ids. A tool that changes many runs or step runs directly in the database while the API runs should do the same, or it can deadlock with an engine pass.

## Agents and tools

- A new hosted service, the agent service, runs the Agent nodes. It follows `MilvaionConfig:WorkflowEngine:Enabled` and its polling interval; a model call may take up to `MilvaionConfig:Agents:ModelTimeoutSeconds`, which lengthens its claims.
- The agents of workflows start jobs and workflows. The jobs are occurrences of the job like a manual trigger, with the model's arguments merged into the job's data (fields the job's data has only when the tool's input schema names them) and the id of the agent's run as their correlation id; they are not steps of the run.
- Workflows have `exposeAsTool` (default `false`, not versioned): whether AI clients may start the workflow as a tool.

## Database

- New tables `WorkflowStepRuns` (from the engine instances above), `WorkflowApprovalTokens`, `WorkflowPayloads`, `WorkflowAgentDecisions`; new columns of `WorkflowRuns`: `ParentRunId`, `ParentStepId`, `ParentIteration`, `Depth`, `NextEvaluationAt`, `EvaluatedAt`, `ClaimedBy`, `ClaimExpiresAt`; of `Workflows`: `ExposeAsTool`. All come with the migrations; nothing has to be done by hand.

