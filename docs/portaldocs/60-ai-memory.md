---
id: ai-memory
title: "Assistant Memory"
sidebar_label: "Assistant Memory"
sidebar_position: 22.71
description: "What the AI assistant remembers between conversations: personal and project memories, how they are used, who may change them and how to correct them."
keywords: [fulow assistant memory, ai memory, remember, project memory, personal memory]
---

# Assistant Memory

The [assistant](./36-ai-assistant.md) does not start from nothing in every conversation. It keeps short facts you told it, one per memory, and reads them at the start of the next conversation.

## Personal and Project Memories

The assistant remembers between conversations. When you tell it something that will matter later ("answer in Turkish", "nightly-sync may fail on Sundays, ignore it") or ask it to remember, it saves a **personal memory** at once; only you have it. A **project memory** is for everybody who uses the assistant in the project: saving one asks for your confirmation and needs `AiAssistantManagement.ManageMemory`.

The most recently used memories (up to 20) are given to the model at the start of every conversation, marked as notes rather than instructions; it searches the rest with `memory_search`. Secret values are replaced by their names before a memory is saved. **Settings → AI → Assistant memory** lists your memories and the project's, where you can add, correct and delete them. A user's memories are deleted with the account, a project's with the project.

## Using Memories Well

- One fact per memory, in a sentence that is still clear months later ("nightly-sync fails on Sundays while the source is offline; ignore it").
- Do not save what the tools can read again (a job's schedule, a worker's version): the assistant would trust an old copy.
- Never secrets. A secret value that reaches a memory is replaced by its name.
- Correct a wrong memory on the settings page rather than arguing with it in a conversation.

## Audit

Every memory saved, changed or deleted, by you or by the assistant, is written to the activity log as `SaveAiMemory` or `DeleteAiMemory`, with the actor `Assistant` when the assistant saved it in a conversation.
