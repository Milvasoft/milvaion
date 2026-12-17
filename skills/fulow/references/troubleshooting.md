# Troubleshooting

Start with `get_overview`, then follow the pattern that fits.

| Symptom | Check | Usual cause and fix |
|---|---|---|
| Job never runs | `get_job`: `isActive`, `cronExpression`, `timeZoneId`, `executeAt`; `list_workers`: is a worker online with that job type? | Paused, wrong cron (Fulow uses six fields, seconds first), excluded by a calendar, or no worker runs the job type. |
| Occurrence stuck in Queued | `get_queue_stats`, `list_workers` | No consumer for the queue, worker at capacity, or a concurrency group/rate limit holding it (`get_limit_usage`). |
| Occurrence stuck in Running | `get_occurrence` last log time, `get_worker` | Worker died; zombie detection will mark it. A missing execution timeout lets it run forever. |
| Fails then succeeds on retry | `list_occurrences` for the job | Transient dependency; keep retries, consider a longer backoff or a rate limit. |
| Fails every time | `get_occurrence` exception, `get_job` data | Bad job data, expired credential, changed endpoint. Compare with the last success (`list_activity_logs` for recent edits). |
| Job turned itself off | `get_job` auto-disable fields | Too many failures in a row; fix the cause, then `set_job_active`. |
| Workflow run failed | `get_workflow_run`: first failed step, its `error` | Then debug that step like a job. Expression errors name the path that was `null`. |
| Workflow waits forever | `get_workflow_run` | An Approval nobody answered, a WaitForEvent whose event never came (`send_workflow_event`), or a Merge waiting for a skipped branch. |
| Many failures at once | `summarize_logs` for the window | One shared cause (database, broker, network). Group by error before touching jobs. |
| API slow or growing | `get_resource_usage` with background services, `get_database_statistics` | Large occurrence or log tables (retention settings), a busy background service. |
| AI step failed | the step's error, AI usage | Budget reached, connection key missing, provider timeout, model refused a tool. |

When you report, give: what failed, since when, how often, the cause with the evidence (log line or exception), and one fix. Ask before running anything.
