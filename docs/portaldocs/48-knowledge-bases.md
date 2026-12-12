---
id: knowledge-bases
title: "Knowledge Bases (RAG)"
sidebar_label: "Knowledge Bases"
sidebar_position: 138
description: "Keep documents in a knowledge base of the project, search them by meaning from workflows and agents, and give agents a conversation memory. Vectors are stored in Milvaion's own PostgreSQL."
keywords: [milvaion rag, knowledge base, vector search, embeddings, agent memory, retrieval augmented generation, pgvector alternative]
---

# Knowledge Bases (RAG)

A knowledge base holds documents of a project, cut into chunks and turned into vectors by an embedding model. Workflows and agents search it by meaning: a question finds the chunks that answer it even when they share no words with it. This is what retrieval augmented generation (RAG) needs: find the right passages, then hand them to a model with the question.

Everything is stored in Milvaion's own PostgreSQL database. There is no separate vector database to run.

## What You Need

- An **AI connection** whose provider has an embedding model (**Settings → AI**). OpenAI, any OpenAI-compatible server (for example Ollama or a local model server) and Gemini can embed. Anthropic has no embedding models.
- The **Knowledge base** permissions for the people who manage them. Agents and workflow steps search with the rights of the run.

## Creating a Knowledge Base

**Settings → Knowledge bases → New knowledge base.**

| Field | Meaning |
|---|---|
| Name | Unique in the project. Workflows and agents refer to the base by it. |
| Description | What the base holds. Agents are told it, so they know when to search it. |
| Connection | The AI connection of the embedding model. |
| Embedding model | For example `text-embedding-3-small` or `nomic-embed-text`. |
| Dimensions | Optional. Shortens the vectors (16 to 8192) when the model supports it; empty keeps the model's own length. |
| Chunk size | Most characters in a chunk, 200 to 8000. Default 1000. |
| Chunk overlap | Characters a chunk repeats from the one before, at most half the chunk size. Default 150. |

The embedding model and dimensions cannot change while the base has documents: old and new vectors would not be comparable. Remove the documents first, or create a new base.

## Adding Documents

Open the base and add a document:

- **Text**: paste it, give it a name.
- **File**: upload `.pdf`, `.docx`, `.xlsx`, `.html`, `.md`, `.txt`, `.csv` or `.json`. The text is read from the file.
- **From a workflow**: a Knowledge node with the `add` operation (see below).

A document is processed in the background: it is read, chunked and embedded, then marked **Ready**. Until then it is not searchable. When the provider fails (rate limit, outage), the document is tried again later and the error is shown next to it. Deleting a base deletes its documents and chunks.

The **Search** box on the page runs the same search agents and workflows use, so you can check what a question finds before you build on it.

## Searching from a Workflow: the Knowledge Node

Add a **Knowledge base** step in the workflow editor. Every text field accepts expressions.

| Operation | Fields | Result |
|---|---|---|
| `add` | `knowledgeBase`, `documentName`, `text` or `file` (a `milvaion://` file ref), `replace` (default true: older documents with the same name are removed once the new one is stored) | `{ documentId, documentName, chunks, characters }`, once the document is searchable |
| `search` | `knowledgeBase`, `query`, `topK` (1 to 50, default 5), `minScore` (0 to 1) | `{ query, results: [{ documentName, chunkIndex, text, score }], context }` |
| `delete` | `knowledgeBase`, `documentName` | `{ deleted }` |

`context` is the text of the results one after another, ready to put into a prompt:

```text
Answer the question using only this information:
{{steps.search.context}}

Question: {{input.question}}
```

The node calls the embedding model, so each run of it counts toward the project's AI usage.

## Giving an Agent a Knowledge Base

In an Agent node, add a tool of kind **Knowledge base** and pick the base. The agent sees the base's name and description and decides itself when to search it, with the question it chooses.

Knowledge base searches only read, so they run without an approval even when the agent's approval setting is "every call". If you want people to approve them too, name the tool in the approval list.

## Conversation Memory for Agents

An agent can remember earlier runs of the same conversation. Turn on **Memory** in the Agent node:

| Field | Meaning |
|---|---|
| Key field | The field of the run input that says who the conversation is with, for example `session` or `userId`. Runs with the same value share a memory. |
| Max messages | How many earlier messages (questions and answers) the model is told, 2 to 100. Default 20. |
| Keep for (days) | How long messages are kept, 1 to 365. Default 30. Older messages are removed every hour. |

Memory belongs to the workflow: two workflows never see each other's conversations, even with the same key. A [Chat trigger](./forms-and-chat) sends a `session` field, so a chat page and an agent with memory on `session` work together without more setup.

## Limits and Tips

- Search compares the question with every chunk of the base in the database. That is fast for thousands to a few hundred thousand chunks; for far more, split the content over several bases.
- Smaller chunks give more precise hits; larger chunks give the model more context per hit. 800 to 1500 characters is a good start for prose.
- Re-add a changed document under the same name with `replace` on: the old version is removed only after the new one is ready, so searches never find nothing in between.
- Deleting a project deletes its knowledge bases and agent memory.

## Related Topics

- [Workflows](./workflows): Agent and Knowledge nodes
- [Forms and Chat](./forms-and-chat): a chat page in front of an agent with a knowledge base
- [Workflow Endpoints](./workflow-endpoints): serve a search as an HTTP API
- [AI Assistant](./ai-assistant) and [AI Worker](./ai-worker): AI connections
