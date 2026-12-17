---
id: ai-assistant
title: AI Assistant
sidebar_position: 22.7
description: Ask about jobs, executions, logs and workflows in the Fulow panel. The assistant uses Fulow's tools with your own permissions and changes nothing without your confirmation.
keywords: [fulow assistant, ai assistant, mcp tools, confirmation, prompt injection]
---

# AI Assistant

The assistant is a chat panel on every page of the dashboard. It answers questions about the current project and can make changes for you. It uses one of the project's [AI connections](./35-ai-worker.md#ai-connections); Fulow ships no model.

## Opening It

The assistant button sits at the bottom of the sidebar (the theme switch moved to the account menu). It opens the assistant next to the sidebar and pushes the page aside, so the page stays usable while you talk; drag its right edge to make it between 360 and 640 pixels wide. **Ctrl+J** (**Cmd+J** on a Mac) opens and closes it, and so does the command palette. Whether it is open and its width are kept between visits.

**Open on its own page** moves the conversation to **/assistant**, with your conversations listed beside it; **/assistant/&lt;id&gt;** opens one directly.

The assistant can open pages for you ("show me the failed runs of nightly-sync", "take me to the AI connections"). It only navigates inside the dashboard and changes nothing by doing so; from the assistant's own page, the conversation goes on in the panel next to the page it opened.

## What It Can Do

It uses the same tools as the [MCP server](./25-mcp-server.md), run inside the API as the signed-in user, in the current project. It can do nothing you could not do yourself: a tool whose permission you lack answers with an error.

| Tool | What happens |
|------|--------------|
| Read-only (list, get, search, summarize) | Runs at once. |
| Everything else (create, update, pause, trigger, cancel, delete, ...) | Waits for your confirmation. |

Whether a tool is read-only is part of its code. Nothing in a conversation can change it.

## Confirming a Call

A call that changes something is shown with the exact tool and arguments. **Run it** runs exactly that, once; **Refuse** drops it for good. Invisible and direction-changing characters in the arguments are shown as escapes.

A confirmation is checked on the server. It works only for the user it was shown to, in that conversation and project, for those arguments, once, and for 15 minutes. Writing "yes" does not confirm anything, and writing a new message drops calls that still wait.

Read the arguments before you confirm. Job data, results and logs are written by programs and other people, and may contain text that tries to make the assistant do something. The assistant is told not to follow such text, but the protection is the confirmation, not the model.

A call whose arguments contain a `{{secret:…}}` reference is refused without being offered. The reference would be filled in with the secret where the job runs, and the model would have chosen where that is. Write such job data yourself.

## Drafting Jobs and Workflows

Describe what you need ("Create a job that calls this URL every Monday at nine, Istanbul time"). The assistant looks up what exists and drafts the job or workflow. A draft that creates or changes one is shown as a diff against what is stored now, field by field; a step setting the draft leaves out shows as removed. It is saved only by the same confirmation, and by the same validation as in the editors: a draft that does not pass is rejected and nothing is saved.

## What Is Sent

Your messages and the results of the tools it uses go to the AI connection you choose. Known secret values are replaced by their names first, as in [failure analysis](./35-ai-worker.md#failure-analysis), and long results are cut. Answers are shown as plain text: they load nothing and run nothing.

## Conversations

Conversations are stored per user and project. Nobody else can read, continue or delete yours. Deleting one removes everything in it; usage records stay. They are deleted with the user account.

**Tools.** The model starts with the tools that read jobs, workflows, runs, failures, workers and logs, plus `find_tools`, which names every other tool and loads the ones it needs (creating and changing things, triggers, apps, key-value entries, limits, reports, workflows exposed as tools). A loaded tool stays for the rest of the conversation. Sending only these keeps every call smaller and helps smaller models choose the right tool. With `ToolCatalog` off, every tool is sent on every call.

**Understanding the request.** Before the assistant starts, a short model call reads your message with the end of the conversation and the page you are on, and writes the request out in full ("why did it fail?" becomes "find out why nightly-sync failed last night"). It is shown under your message as **Understood**, folded; the assistant gets both, and your words win where they differ. The tools it names are loaded at once. When going on without an answer would change or build the wrong thing (which of two jobs, delete or only pause), it asks one question with up to three answers to click instead, and the assistant waits for your answer. It calls no tool and changes nothing. Its cost appears on **AI usage** as `assistant-refine`; turn it off with `RefineRequests`.

## Tables and Charts

When the answer is rows or numbers ("failures per day this week", "which workers are busiest"), the assistant shows them as a table, a chart or a list of values, drawn the same way as an [app](57-apps.md) component. It reads the data with a read-only tool, as you. **Pin to an app** opens the app you pick in the designer with the component added at the bottom, reading the same tool with the same arguments; save the app to keep it. The pinned component stays live: it reads the data again whenever the app is opened.

## Memory

The assistant remembers between conversations. When you tell it something that will matter later ("answer in Turkish", "nightly-sync may fail on Sundays, ignore it") or ask it to remember, it saves a **personal memory** at once; only you have it. A **project memory** is for everybody who uses the assistant in the project: saving one asks for your confirmation and needs `AiAssistantManagement.ManageMemory`.

The most recently used memories (up to 20) are given to the model at the start of every conversation, marked as notes rather than instructions; it searches the rest with `memory_search`. Secret values are replaced by their names before a memory is saved. **Settings → AI → Assistant memory** lists your memories and the project's, where you can add, correct and delete them. A user's memories are deleted with the account, a project's with the project.

## Documentation

The assistant searches this documentation with `docs_search`, which is built into the server, and answers questions about how Fulow works from it. It needs no AI connection of its own and no embeddings.

**Long conversations.** Once a conversation grows past about 100,000 tokens, the assistant summarizes its earlier messages in one extra model call and reads the summary in their place; the newest four messages of yours and everything after them stay as they were. You still see every message, and a note says when this happened. Between two summaries the start of the conversation does not change, so the provider can answer it from its [prompt cache](./35-ai-worker.md#prompt-cache).

Every model call counts as usage and is subject to [budgets](./35-ai-worker.md#budgets). **Stop** ends the current answer; what was written so far stays, and the provider may charge for it. A tool you confirmed that is already running is not interrupted.

## Local and Small Models

The assistant works with cloud models and with models on your own servers (Ollama, vLLM, llama.cpp and other OpenAI-compatible servers). What it expects from a model is set per [AI connection](./35-ai-worker.md#ai-connections) under **Model**; each field left empty takes the value of the model's family:

| Field | Meaning | Families |
|---|---|---|
| Context window | Tokens the model reads at once. A conversation is summarized when it reaches 60% of it, or `CompactAtTokens`, whichever comes first | Claude 200K; GPT, Llama, larger Qwen and Mistral, DeepSeek 128K; Gemini 1M; small Qwen and Mistral, Gemma 32K; Phi 16K; unknown 32K |
| Tools at once | How many tools the model is offered at once | 8 for a small model, 40 otherwise |
| Small model | A small model always gets the request [written out](#conversations) first, even when `RefineRequests` is off, and keeps only the tools it loaded last | GPT mini/nano, Gemini Flash-Lite, Llama 1-11B, Qwen up to 14B, Ministral and Mistral 7B/Small/Nemo, Phi, Gemma |
| Tool calls as JSON | For models that cannot call tools: the tools are described in the instructions, the model answers with one JSON object (`{"tool_calls":[…]}` or `{"text":…}`) and Fulow turns it into tool calls. The answer then arrives in one piece instead of word by word | Phi, Gemma |
| Use for the assistant's quick steps | Writing requests out and summarizing long conversations go to this connection instead of the conversation's. One connection of a project at most | - |

**Test** on the connections page shows which way of calling tools works with the model. A model that calls the test tool neither way will not work well with the assistant.

A typical split: the conversation on a large cloud model, the quick steps on a small local one. In a closed network, everything local: a 30B-class model or larger for conversations, a small one for the quick steps.

Changes always ask for confirmation, whatever the model. The scenarios in `tests/agent-evals` replay recorded answers in CI; to try a model, record its answers to the same messages and replay them (see the README there).

## Background Agent

The background agent works without a conversation. Turn it on under **Settings > AI > Background agent**, choose the AI connection it uses, and pick the events it investigates:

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

## Permission and Limits

The panel appears for users with `AiAssistantManagement.Use`. API keys cannot use it.

| `FulowConfig:Assistant` | Default | Meaning |
|----------------------------|---------|---------|
| `MaxTurns` | 12 | Model calls per message |
| `MaxOutputTokens` | 8192 | Output tokens per model call |
| `MaxConversationTokens` | 2000000 | Tokens a conversation may use in all its model calls; input read from the prompt cache counts a tenth |
| `CompactAtTokens` | 100000 | Size past which earlier messages are summarized |
| `KeepTurnsOnCompaction` | 4 | Messages of yours that stay as they are when summarizing |
| `ToolCatalog` | true | Start with a core set of tools and load the rest with `find_tools` |
| `RefineRequests` | true | Write every message out with a short model call first, and ask when it is ambiguous |
| `MaxMessageLength` | 8000 | Characters per message |
| `MaxToolResultLength` | 20000 | Characters of a tool result given to the model |
| `MaxToolCallsPerTurn` | 10 | Tool calls per model call |
| `ConfirmationMinutes` | 15 | How long a confirmation can be given |
| `ModelTimeoutSeconds` | 300 | Timeout of a model call |
| `ToolTimeoutSeconds` | 60 | Timeout of a tool call |

A reverse proxy in front of the API must not buffer `text/event-stream` responses.
