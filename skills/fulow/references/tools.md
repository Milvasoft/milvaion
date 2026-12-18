# Fulow MCP tools

Read-only tools run freely. Tools marked **changes** create, change, run or delete something: confirm with the user first. Every tool checks the caller's permission.

## Project and overview
| Tool | Use |
|---|---|
| `get_current_project` | Which project the calls run in. |
| `list_projects` | Projects the caller can use. |
| `get_overview` | One-call summary: jobs, failures, workers, workflow runs. Start here. |

## Jobs and occurrences
| Tool | Use |
|---|---|
| `list_jobs`, `get_job` | Find jobs; full definition, schedule, data, retry and timeout settings. |
| `list_occurrences`, `get_occurrence` | Executions; one execution with logs, result and exception. |
| `list_tags` | Tags in use. |
| `create_job`, `update_job`, `delete_job` | **changes.** `create_job` needs `workerId` and `selectedJobName` from `list_workers`. |
| `set_job_active`, `set_job_auto_disable` | **changes.** Pause/resume; auto-disable after repeated failures. |
| `trigger_job` | **changes.** Runs the job now. |
| `cancel_occurrence`, `delete_occurrences` | **changes.** `delete_occurrences` takes a list. |

## Failures and logs
| Tool | Use |
|---|---|
| `list_failures`, `get_failure` | Executions that used up their retries. The first place to look. |
| `summarize_failures` | The same failures grouped by error, with the ids of each group. Use it for causes and before `resolve_failures` on many; do not open them one by one. |
| `resolve_failures`, `delete_failures` | **changes.** Take lists; one call for all ids. |
| `summarize_logs` | Counts by level, job and message pattern for a window. Use before searching. |
| `search_logs` | Log lines, narrowed by what the summary showed. |
| `list_activity_logs` | Who changed what, when. |

## Workflows and runs
| Tool | Use |
|---|---|
| `list_workflows`, `get_workflow` | Find workflows; steps, edges, settings. |
| `validate_workflow` | Checks a definition without saving. |
| `create_workflow`, `update_workflow`, `update_workflow_step`, `delete_workflow` | **changes.** |
| `set_workflow_active` | **changes.** |
| `list_workflow_runs`, `get_workflow_run` | Runs and the state of every step. |
| `trigger_workflow` | **changes.** Starts a run with input. |
| `rerun_workflow_run`, `reschedule_workflow_run`, `cancel_workflow_run` | **changes.** |
| `send_workflow_event` | **changes.** Wakes WaitForEvent steps. |

## Workers
| Tool | Use |
|---|---|
| `list_workers`, `get_worker` | Workers, instances, capacity and the job types each runs. |
| `delete_worker` | **changes.** |

## Insight
| Tool | Use |
|---|---|
| `get_system_health` | API, database, Redis, broker, workers. |
| `get_queue_stats`, `get_queue_info` | Queue depth and consumers. |
| `get_job_statistics` | Success rate, durations, counts. |
| `get_database_statistics`, `get_resource_usage` | Storage; API memory, CPU and background services. |
| `list_reports`, `get_latest_report`, `get_report` | Generated reports (failure trend, slow jobs, worker throughput, ...). |
| `get_configuration`, `list_notifications`, `list_permissions` | Server settings, notifications, the caller's permissions. |

## Apps
| Tool | Use |
|---|---|
| `list_apps`, `get_app` | Apps and their definitions. |
| `create_app`, `update_app`, `delete_app`, `rotate_app_address` | **changes.** |

## Triggers, limits, calendars
| Tool | Use |
|---|---|
| `list_triggers` | Event triggers of workflows. |
| `create_trigger`, `update_trigger`, `delete_trigger` | **changes.** |
| `list_limits`, `get_limit_usage` | Rate limits and concurrency groups; current use. |
| `save_rate_limit`, `delete_rate_limit`, `save_concurrency_group`, `delete_concurrency_group` | **changes.** |
| `list_exclusion_calendars`, `get_exclusion_calendar` | Days jobs must not run. |
| `create_exclusion_calendar`, `update_exclusion_calendar`, `delete_exclusion_calendar` | **changes.** |

## Documentation and memory
| Tool | Use |
|---|---|
| `docs_search` | Fulow documentation sections for a question. Search before answering how something works. |
| `read_guide` | A part of this guide by topic: `tools`, `workflows`, `troubleshooting`, `apps`. |
| `memory_search` | What earlier conversations saved: the user's and the project's facts and preferences. |
| `remember`, `forget` | Personal memory of the signed-in user. Runs at once. |
| `remember_for_project`, `forget_for_project` | **changes** what everybody's assistant reads; needs `AiAssistantManagement.ManageMemory`. |

## Key/value store and Git sync
| Tool | Use |
|---|---|
| `list_kv_entries`, `get_kv_entry` | Project key/value store. |
| `set_kv_entry`, `delete_kv_entry` | **changes.** |
| `get_git_sync_status`, `plan_git_pull` | Git sync state; what a pull would change. |

## Import and settings
| Tool | Use |
|---|---|
| `plan_import` | What an import (Hangfire, Quartz, cron files, ...) would create. |
| `apply_import` | **changes.** |
| `get_settings` | Settings. |
| `update_branding`, `configure_notification` | **changes.** |

## Workflow tools
Workflows marked "expose as tool" appear as `workflow_<name>` tools. Calling one starts a run: **changes**.

## Prompts
`diagnose_job`, `overnight_review`, `explain_workflow`, `fulow_guide` (this guide).
