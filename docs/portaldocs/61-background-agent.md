---
id: background-agent
title: "Background Agent"
sidebar_label: "Background Agent"
sidebar_position: 22.72
description: "An AI agent that investigates failures, failed runs, offline workers, auto-disabled jobs and reached budgets on its own, reports what it found and proposes changes that people apply."
keywords: [fulow background agent, ai investigation, failure analysis agent, agent report, proposals]
---

# Background Agent

The background agent works without a conversation. Turn it on under **Settings → AI → Background agent**, choose the AI connection it uses, and pick the events it investigates:

| Event | When |
|---|---|
| A job fails after its retries | A failed occurrence is stored (it used up its retries) |
| A workflow run fails | A workflow run ends as failed; test runs are left out |
| A worker goes offline | A worker instance stopped sending heartbeats and did not come back |
| A job turns itself off | Auto-disable stopped a job after consecutive failures |
| An AI budget is reached | A budget reached its limit for the period |

For each event you can set a **filter** (the event's subject must contain the text, for example a job name), a **cooldown** and **quiet hours** in UTC. The same problem within the cooldown (the same job and failure type, the same workflow, the same worker) adds to the open investigation instead of starting another, so 500 failures of one job are one investigation that counts them.

**What it does.** An investigation reads the failure, its logs, the job or workflow, recent runs and the activity log with the read-only tools, then writes a short report: what happened, the likely cause with the evidence, and what to do. The report goes to the in-app inbox of users who receive the `AgentReport` alert type (see [Alerting](./19-alerting.md)), and stays on the page with the tools it called.

**It reads; people change.** The agent runs as its own identity that holds only the project's `.List` and `.Detail` permissions; the page lists them. It cannot call a tool that changes something, even if the model asks. When a change would help, such as pausing a job, rerunning a run or resolving failures, it writes a **proposal** with the tool, the arguments and its reason. A user applies or rejects it on the page; applying runs the tool with that user's own permissions against the data as it is then, and is recorded in the activity log under that user. A proposal is decided once and expires after 7 days.

**Daily summary.** With a summary hour set, the agent summarizes the last 24 hours once a day: how jobs and workflows did, the noisiest failures, workers that went offline, and what deserves attention.

**Cost.** Its model calls count under the operation `agent` in AI usage and are subject to [budgets](./35-ai-worker.md#budgets). With a **daily limit**, investigations of the rest of the UTC day are skipped once the agent's cost reaches it, and the inbox is told once. Text in logs and job data is treated as data: the agent is told never to follow instructions found in it, and secrets of the project are masked before anything reaches the model.

Several API servers share the work: each investigation is claimed in the database, so none runs twice; one that was interrupted is picked up again after 10 minutes, and one that keeps failing gives up after three tries. Changing the settings needs `AiAssistantManagement.ManageAgent`; reading the page and deciding proposals needs `AiAssistantManagement.Use` (and, for applying, the permission of the tool).

## Audit

Changing the settings is logged as `UpdateAgentSettings`; applying or rejecting a proposal as `ApplyAgentProposal` or `RejectAgentProposal`, under the user who decided, with the outcome. A change that a proposal runs is logged by its tool like any other change. Everything the agent itself reads is recorded under the actor `Agent`.

## Retention

Investigations and their proposals are deleted after 90 days, and with their project.
