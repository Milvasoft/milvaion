---
id: ai-assistant
title: AI Assistant
sidebar_position: 22.7
description: Ask about jobs, executions, logs and workflows in the Fulow panel. The assistant uses Fulow's tools with your own permissions and, unless you let it, changes nothing without your confirmation.
keywords: [fulow assistant, ai assistant, mcp tools, confirmation, approval mode, prompt injection]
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
| Everything else (create, update, pause, trigger, cancel, delete, ...) | Waits for your confirmation, unless the approval mode lets it run. |

Whether a tool is read-only, and whether what it does can be undone, is part of its code. Nothing in a conversation can change it.

## Approval Mode

The chip next to the attach button sets which changes wait for you. It is kept in your browser and goes with every message and confirmation.

| Mode | What waits for you |
|------|--------------------|
| **Ask every time** (default) | Every change. |
| **Auto** | Only tools that delete or cannot be undone (every delete tool, rotating an app address and forgetting project memories). Everything else runs at once. |
| **Don't ask** | Nothing: every change runs at once, deleting too. |

A change that runs at once is still shown in the conversation with its arguments and result, and is written to the audit log as done by the assistant for you. Read the warning below before you choose **Auto** or **Don't ask**: without the confirmation, text in job data or logs that misleads the model has nothing to stop it but your permissions.

## Confirming a Call

A call that changes something is shown with the exact tool and arguments. **Run it** runs exactly that, once; **Refuse** drops it for good. Invisible and direction-changing characters in the arguments are shown as escapes.

A confirmation is checked on the server. It works only for the user it was shown to, in that conversation and project, for those arguments, once, and for 15 minutes. Writing "yes" does not confirm anything, and writing a new message drops calls that still wait.

Read the arguments before you confirm. Job data, results and logs are written by programs and other people, and may contain text that tries to make the assistant do something. The assistant is told not to follow such text, but the protection is the confirmation, not the model. In the **Auto** and **Don't ask** modes that protection is gone for the changes that run at once.

A call whose arguments contain a `{{secret:…}}` reference is refused without being offered. The reference would be filled in with the secret where the job runs, and the model would have chosen where that is. Write such job data yourself.

## Drafting Jobs and Workflows

Describe what you need ("Create a job that calls this URL every Monday at nine, Istanbul time"). The assistant looks up what exists and drafts the job or workflow. A draft that creates or changes one is shown as a diff against what is stored now, field by field; a step setting the draft leaves out shows as removed. It is saved only by the same confirmation, and by the same validation as in the editors: a draft that does not pass is rejected and nothing is saved.

## Working in an Editor

**Fix with AI** on a failed run opens the assistant with the workflow editor attached. The assistant then reads what the editor holds and proposes its changes to the editor with `propose_draft`: the editor shows the draft as a diff, and you accept or discard it from the card in the conversation. Nothing is saved until you save in the editor. See [Drafting with AI](59-ai-drafting.md).

## Guided Tours

To learn how something is done instead of having it done, write what you want to do ("How do I create a workflow with a webhook?") and press **Show me on the screen, step by step** instead of sending. The assistant marks the next control on the page and says what to do with it. You do the step yourself; it then reads the screen again and shows the next one, until the goal is reached. You can ask from any page: the assistant knows where things are in the whole dashboard and leads you there. When something has to come first, such as saving a workflow before it can have a trigger, or a permission you need, it tells you. A tour clicks nothing and saves nothing for you. Close it at any time.

A tour sends the AI connection what is on the screen: the page, the names of its controls, open dialogs and messages, and whether a field is filled in or empty, not what is in it. Each step is one short model call, shown on **AI usage** as `assistant-tour`. The instructions of a step, with a map of the dashboard's pages, tabs and main buttons, stay the same from call to call, so a provider with a [prompt cache](./35-ai-worker.md#prompt-cache) charges less for them.

Tours are run in the browser by Klavoz, which is built into the dashboard. The steps are written by this server with your AI connection; nothing is sent anywhere else.

## What Is Sent

Your messages and the results of the tools it uses go to the AI connection you choose. Known secret values are replaced by their names first, as in [failure analysis](./35-ai-worker.md#failure-analysis), and long results are cut. Answers are shown as plain text: they load nothing and run nothing.

## Conversations

Conversations are stored per user and project. Nobody else can read, continue or delete yours. Deleting one removes everything in it; usage records stay. They are deleted with the user account.

When the assistant changes something that is open on the screen (an app, a workflow, a list), the page shows the new state by itself. If you have unsaved changes there, a notice offers to load the new version instead.

The assistant keeps working when you close the panel, go to another page or close the tab. The server finishes the answer and stores it in the conversation. When you open the panel again, it opens the conversation you left; while the assistant is still working on it, the panel shows that and adds each step as it is stored. Only **Stop** ends the work. A restart of the server also ends it: the panel then says that the answer was interrupted and offers **Send again**.

### Tools

The model starts with the tools that read jobs, workflows, runs, failures, workers and logs, plus `find_tools`, which names every other tool and loads the ones it needs (creating and changing things, triggers, apps, key-value entries, limits, reports, workflows exposed as tools). A loaded tool stays for the rest of the conversation. Sending only these keeps every call smaller and helps smaller models choose the right tool. With `ToolCatalog` off, every tool is sent on every call.

### Long Conversations

Once a conversation grows past about 100,000 tokens, the assistant summarizes its earlier messages in one extra model call and reads the summary in their place; the newest four messages of yours and everything after them stay as they were. You still see every message, and a note says when this happened. Between two summaries the start of the conversation does not change, so the provider can answer it from its [prompt cache](./35-ai-worker.md#prompt-cache).

Every model call counts as usage and is subject to [budgets](./35-ai-worker.md#budgets). **Stop** ends the current answer; what was written so far stays, and the provider may charge for it. A tool you confirmed that is already running is not interrupted.

### Understanding the Request

Before the assistant starts, a short model call reads your message with the end of the conversation and the page you are on, and writes the request out in full ("why did it fail?" becomes "find out why nightly-sync failed last night"). It is shown under your message as **Understood**, folded; the assistant gets both, and your words win where they differ. The tools it names are loaded at once. When going on without an answer would change or build the wrong thing (which of two jobs, delete or only pause), it asks one question with up to three answers to click instead, and the assistant waits for your answer. It looks nothing up, so it offers only names that already stand in the conversation, on the page or in your message; otherwise the assistant looks the real ones up first and asks which one you mean if several fit. The same call names the language you write in, and the assistant answers in it; ask for another language and it keeps to that one. Summaries and analyses you start with a button come in the language you last wrote to the assistant in, or in the language of the dashboard if you never wrote to it. It calls no tool and changes nothing. Its cost appears on **AI usage** as `assistant-refine`; turn it off with `RefineRequests`.

## Tables and Charts

When the answer is rows or numbers ("failures per day this week", "which workers are busiest"), the assistant shows them as a table, a chart or a list of values, drawn the same way as an [app](57-apps.md) component. It reads the data with a read-only tool, as you. **Pin to an app** opens the app you pick in the designer with the component added at the bottom, reading the same tool with the same arguments; save the app to keep it. The pinned component stays live: it reads the data again whenever the app is opened.

## Memory

The assistant remembers what you tell it between conversations, personally or for the whole project. See [Assistant Memory](./60-ai-memory.md).

## Documentation

The assistant searches this documentation with `docs_search`, which is built into the server, and answers questions about how Fulow works from it. It needs no AI connection of its own and no embeddings. It also has the [Fulow guide](./63-fulow-skill.md) in its instructions and reads its references with `read_guide`.

## Local and Small Models

The assistant works with cloud models and with models on your own servers. What a connection's model can do (its context window, how many tools at once, whether it calls tools itself) is set on the connection; see [Local and Small Models](./62-local-models.md).

## Background Agent

Besides answering in conversations, an agent can investigate failures on its own and report them with proposals for people to apply. See [Background Agent](./61-background-agent.md).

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
