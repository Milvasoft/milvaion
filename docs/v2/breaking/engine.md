# Breaking changes: workflow engine

## Definition version 2

- Steps have `key`, `config`, `input`. `nodeConfigJson`, `dataMappings` and `jobDataOverride` are gone from the API and the MCP tools. An update must send existing steps with their key; without it, it is rejected, so that a client of the old API cannot erase configuration and input.
- Stored definitions and versions are upgraded on read and written back when the API starts. There is no schema migration.
- `stepJobData` is applied after the step's input; it was applied before data mappings.
- A job data override is merged into the job's data object by object; it replaced top-level keys before.

What changes for upgraded workflows:

- **Conditions** are rewritten as expressions. A condition that is empty or cannot be read fails at that step; before, it took the `true` branch. Check them before upgrading. An ordering comparison with text that is not a number fails the step, with a missing value it is false; both were true before. A result that is not JSON fails a field check; it was ignored before. Numbers are read in the invariant culture.
- **Data mappings** become input. A value that cannot be found, or whose source step was skipped, is passed as `null`; the mapping was skipped before, so the job's own value stayed. A mapping without a step id reads from the parent steps; it read from any completed step of the run before. `*` passes the whole result; it passed nothing before. A mapping or override that cannot be read fails the step; it was dropped before.
- A value that contains a secret reference (`{{secret:name}}`) fails the step. It was resolved before.
- Text with `{{` in a job data override stays literal.

## Run-time step data

- `stepJobData` that is not a JSON object is rejected by the trigger call. In a run created earlier it fails the step, and so does `stepJobData` for a job whose own data is not a JSON object. Both were dropped before.

## Continue on failure

- Steps that depend on a failed step, directly or through other steps, are skipped. They ran before. A Condition node that reads the failed step's status or error still runs.
- `MaxStepRetries` applies. It was ignored with this strategy before.

## Branches, ports and retries

- A branch that is not taken is skipped to its end. Before, only the steps on the port were skipped; a step after a skipped step ran, and a nested condition was evaluated.
- An edge with a port that its source does not have is rejected on save.
- A permanent job error is not retried by the engine. `MaxStepRetries` retried it before.
- A step that could not be published fails with "Failed to publish to the message broker" (it named RabbitMQ).
- The .NET worker reports a permanent failure with the prefix `[PERMANENT FAILURE]` in the exception of the occurrence.
