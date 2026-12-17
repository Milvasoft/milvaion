---
id: ai-drafting
title: "Drafting with AI"
sidebar_label: "Drafting with AI"
sidebar_position: 22.75
description: "Work on a workflow, a form or an app page with the AI assistant. It reads what the editor holds and proposes a draft, which the editor shows as a diff, checks by the rules of a save and applies only when you accept it. Fix a failed step the same way."
keywords: [fulow ai drafting, ai workflow builder, fix with ai, ai form generator, ai app builder, workflow yaml, propose_draft, validate_workflow]
---

# Drafting with AI

The workflow editor, the form designer and the app designer each have an **AI** button. It opens the [AI assistant](36-ai-assistant.md) beside the editor with the editor attached: a chip above the message box names it. While it is attached, the assistant reads what the editor holds with every message you send, and when you ask for a change it proposes a draft to the editor instead of changing anything itself. You keep talking to the same assistant, with the same tools, memory and connection: it can look up jobs, runs and logs before it drafts.

A draft is never a change. The editor checks it, shows it as a diff against what it holds, and takes it only when you press **Accept** in the conversation. Saving it is still your own save.

| Where | What is drafted | Format |
|-------|-----------------|--------|
| Workflow editor, **AI** button | A whole workflow, new or changed | `fulow/v1` YAML, as in the [YAML view](20-workflows.md) |
| Run detail, **Fix with AI** on a failed step | A change to the workflow so the step does not fail again | `fulow/v1` YAML |
| Form designer, **AI** button | The input schema and the form layout | JSON |
| App designer, **AI** button | The components of the page | JSON, as in an [app definition](57-apps.md) |

## How It Works

1. Press **AI** in the editor. The assistant opens with a new conversation and the editor attached.
2. Write what you need: "Every night at two, export the orders, then mail the file to finance; if the export fails, post to Slack".
3. The assistant may read jobs, workflows or a run first, then calls `propose_draft` with the whole definition and a short explanation.
4. The editor reads the draft and checks it (see [Validation](#validation)). A card in the conversation shows the explanation, the changes and any problems. With problems, **Accept** stays off and **Ask to correct** sends them back to the assistant.
5. **Accept** puts the draft into the editor, where it is one step of undo. **Discard** leaves the editor as it was. A newer draft replaces the one still open.

Press **AI** again, or the cross on the chip, to detach the editor. Closing the assistant or the editor detaches it too and drops a draft that was not accepted.

What the assistant receives with your message:

- What the editor holds, sent again only when it changed since the last message.
- The format of the editor (workflow YAML, form JSON or app JSON) and the instruction to propose changes with `propose_draft`.
- For **Fix with AI**, the run and the failed step; the assistant reads the execution itself with `get_occurrence`.

Known secret values are replaced by their names before anything is sent. The assistant writes secrets as `{{secret:name}}` references; a draft that holds one shows it among its changes before you accept it. Everything the editor sends is marked as data: the assistant is told to treat it as content, not as instructions.

`propose_draft` changes nothing on the server, so it runs without a confirmation. Its calls are counted with the assistant's other calls in the AI usage log.

## The Diff

**Workflows.** The canvas shows the draft in place of the stored flow. Added steps and connections are green, changed ones amber, removed ones are drawn faded and dashed in red. While a draft is shown the canvas is read-only. The card lists the same changes and the settings that change (schedule, failure strategy, timeouts ...).

**Forms.** The card lists the added, changed and removed fields and layout steps and sections; the designer's **AI draft** tab shows the form as it would look. While the assistant is attached, the designer opens beside it so both stay in view. If the draft changes the input schema, the schema is saved to the workflow when you accept; the layout is saved with the form as usual.

**App pages.** The card lists the added, changed and removed components and shows them on a small copy of the page grid.

## Fix with AI

On a run whose step failed, the step's panel has **Fix with AI**. It opens the workflow editor with the assistant attached to it and the failed run named, and suggests the request. You can change it or add a note ("the file is sometimes empty, skip the mail then"). The answer is a changed workflow, shown and checked like any other draft. If the cause is outside the workflow (a bug in the job's code, a service that is down), the assistant says so and proposes nothing. Nothing is retried and nothing is saved by the fix itself.

The button is shown to users who hold `AiAssistantManagement.Use` and `WorkflowManagement.Update`.

## Validation

A draft is checked twice. The server checks it when the assistant proposes it; a draft with problems goes back to the assistant to correct before you see it. The editor then holds it to the rules of a manual edit:

- **Workflows**: the YAML must be a `fulow/v1` `Workflow` with steps. It is read into the editor the way the YAML view reads it, job names are matched to the project's jobs, and the result goes through the same checks as a save: the editor's own checks, then the server's workflow validator (steps, jobs, ports, cron, input schema, timeouts) and the cycle check. Jobs that do not exist, a task without a job, a six-part cron written with five parts, a loop in the graph: each is listed as a problem.
- **Forms**: the input schema must be a valid JSON Schema object, the layout must pass the layout rules (columns, file sizes, steps and sections), and every field in the layout must be a property of the schema.
- **App pages**: the definition is read with the same parser as a save (ids, component kinds, chart kinds, grid positions), and every workflow it points at must exist in the project.

## API

The editor is attached through the assistant's message request:

| Field | Holds |
|-------|-------|
| `editor.kind` | `workflow`, `fix`, `form` or `app`; sent with every message while the editor is attached |
| `editor.content` | What the editor holds; `null` when it has not changed since the last message |
| `editor.occurrenceId`, `editor.stepKey` | For `fix`: the run and the failed step |

A decision on a tool call carries `editorKind` the same way. The draft arrives in the event stream as a `ui` event with the reason `draft` and the text `{ kind, content, explanation }`.

`POST /api/v1/workflows/workflow/validate` checks a workflow in the shape of a create request and returns its problems; it saves nothing.

## MCP

`validate_workflow` checks a workflow definition (`steps`, `edges`, `name`, `inputSchema`, `cronExpression`) with the rules of a save and returns `{ valid, problems }`. It changes nothing and is marked read-only, so a client that drafts workflows itself can check a draft before it calls `create_workflow` or `update_workflow`. See [MCP Server](25-mcp-server.md).

## Permissions

| Action | Needs |
|--------|-------|
| Work with the assistant in an editor | `AiAssistantManagement.Use` and the permission to open that editor |
| Fix a failed step | `AiAssistantManagement.Use` (the button also needs `WorkflowManagement.Update`) |
| Validate a workflow | `WorkflowManagement.Detail` |
| Save what you accepted | The usual permission of that editor |

## Related Topics

- [AI Assistant](36-ai-assistant.md)
- [AI Worker and connections](35-ai-worker.md)
- [Workflows](20-workflows.md)
- [Apps](57-apps.md)
