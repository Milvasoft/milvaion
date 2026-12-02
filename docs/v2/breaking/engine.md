# Breaking changes: workflow engine

## Conditions

- A condition that is empty or cannot be parsed is rejected on save. Workflows saved earlier with such a condition fail at that step; before, they took the `true` branch. Check them before upgrading.
- A clause may only name a Task step before the condition, and a condition needs at least one Task step before it.
- An ordering comparison (`>`, `<`, `>=`, `<=`) with a value that is not a number fails the step. With a missing value it is false. Both were true before.
- A step result that is not JSON fails a `$.field` check; it was ignored before.
- Numbers are read in the invariant culture, whatever the server's culture.
- A condition after a Merge checks the Task steps behind the Merge.

## Data mappings

- Malformed mappings, and mappings from a step that does not come before this one, are rejected on save.
- A mapping whose value cannot be found fails the step; it was skipped before. A source step that was skipped is still left out.
- A mapping without a step id reads from the parent steps (the closest Task steps before this one). It read from any completed step of the run before.
- `*` maps the whole result. It mapped nothing before.
- A JSON `null` in the source is mapped; it was skipped before.

- A mapped value that contains a secret reference (`{{secret:name}}`), or a mapping that creates one in the job data, fails the step. It was resolved before.

## Job data override

- A Job Data Override that is not a JSON object is rejected on save; it was saved as `{}` before. One saved earlier fails the step, and so does an override for a job whose own data is not a JSON object. Both were dropped before.

## Run-time step data

- `stepJobData` that is not a JSON object is rejected by the trigger call. In a run created earlier it fails the step, and so does `stepJobData` for a job whose own data is not a JSON object. Both were dropped before.

## Continue on failure

- Steps that depend on a failed step, directly or through other steps, are skipped. They ran before. A Condition node that checks the failed step's `@status` still runs.
- `MaxStepRetries` applies. It was ignored with this strategy before.
