---
id: ai-drafting
title: "Drafting with AI"
sidebar_label: "Drafting with AI"
sidebar_position: 22.75
description: "Describe a workflow, a form or an app page and let one of your AI connections draft it in the editor. Fix a failed step with AI. Every draft is shown as a diff, checked by the rules of a save and applied only when you accept it."
keywords: [milvaion ai drafting, ai workflow builder, fix with ai, ai form generator, ai app builder, workflow yaml, validate_workflow]
---

# Drafting with AI

The workflow editor, the form designer and the app designer can ask a model for a draft. You describe what you need, read what will be sent, and send it to one of the project's [AI connections](./35-ai-worker.md#ai-connections); Milvaion ships no model and you bring your own provider key. The answer is a draft, never a change: it is checked, shown as a diff against what the editor holds, and lands in the editor only when you press **Accept**. Saving it is still your own save.

| Where | What is drafted | Answer format |
|-------|-----------------|---------------|
| Workflow editor, **AI** button | A whole workflow, new or changed | `milvaion/v1` YAML, as in the [YAML view](20-workflows.md) |
| Run detail, **Fix with AI** on a failed step | A change to the workflow so the step does not fail again | `milvaion/v1` YAML |
| Form designer, **AI** tab | The input schema and the form layout | JSON |
| App designer, **AI** button | The components of the page | JSON, as in an [app definition](57-apps.md) |

## How a Draft Is Made

1. Write the request in the panel: "Every night at two, export the orders, then mail the file to finance; if the export fails, post to Slack".
2. Press **Review what will be sent**. The panel shows the exact text that would go to the model and lets you pick the connection.
3. Press **Send**. The model answers with a short explanation and the draft.
4. The draft is checked (see [Validation](#validation)). If it has problems they are listed and **Accept** stays off. **Ask AI to correct them** sends the draft back with the list of problems, again after you see what is sent.
5. A draft without problems is shown as a diff. **Accept** puts it into the editor, where it is one step of undo; **Discard** leaves the editor as it was.

What the model receives:

- The request.
- The current workflow, form or page, so it changes what you have instead of starting over.
- For workflows, the names of the project's jobs (up to 300), so steps point at jobs that exist. For workflows and apps, the names and ids of the project's workflows (up to 200).
- For **Fix with AI**, also the failed execution: its status, the exception, the job data, the result and the end of the logs, as in [failure analysis](./35-ai-worker.md#failure-analysis).

Known secret values are replaced by their names before anything is sent, and the same masking is applied to the answer. A draft can therefore hold a secret's name where the stored workflow held its value; check such fields before you save. Everything you send is wrapped as data: the model is told to treat the workflow, logs and job data as content, not as instructions.

The text sent is fixed when you review it. **Send** carries a hash of that text and is refused if what would be sent has changed since (a new run, a changed job), so the model never gets something you did not see. Each call is written to the AI usage log of the connection with its operation (`draft-workflow`, `draft-fix`, `draft-form`, `draft-app`), tokens and the user.

## The Diff

**Workflows.** The canvas shows the draft in place of the stored flow. Added steps and connections are green, changed ones amber, removed ones are drawn faded and dashed in red. While a draft is shown the canvas is read-only. The panel lists the same changes, and the settings that change (schedule, failure strategy, timeouts ...).

**Forms.** The panel lists the added, changed and removed fields and layout steps and sections, and shows the form as it would look. If the draft changes the input schema, the schema is saved to the workflow when you accept; the layout is saved with the form as usual.

**App pages.** The panel lists the added, changed and removed components and shows them on a small copy of the page grid.

## Fix with AI

On a run whose step failed, the step's panel has **Fix with AI**. It opens the workflow editor with the AI panel ready and the failed execution attached. You can add a note ("the file is sometimes empty, skip the mail then"). The answer is a changed workflow, shown and checked like any other draft. Nothing is retried and nothing is saved by the fix itself.

The button is shown to users who hold `AiAssistantManagement.Use` and `WorkflowManagement.Update`.

## Validation

A draft is held to the rules of a manual edit before it is shown:

- **Workflows**: the YAML must be a `milvaion/v1` `Workflow` with steps. It is read into the editor the way the YAML view reads it, job names are matched to the project's jobs, and the result goes through the same checks as a save: the editor's own checks, then the server's workflow validator (steps, jobs, ports, cron, input schema, timeouts) and the cycle check. Jobs that do not exist, a task without a job, a six-part cron written with five parts, a loop in the graph: each is listed as a problem.
- **Forms**: the input schema must be a valid JSON Schema object, the layout must pass the layout rules (columns, file sizes, steps and sections), and every field in the layout must be a property of the schema.
- **App pages**: the definition is read with the same parser as a save (ids, component kinds, chart kinds, grid positions), and every workflow it points at must exist in the project.

An answer that was cut off by the token limit is reported as such and cannot be accepted.

## API

| Endpoint | Does |
|----------|------|
| `POST /api/v1/aidrafts/preview` | Builds the text that would be sent for a request and returns it with its hash and the connections you can use |
| `POST /api/v1/aidrafts` | Sends a reviewed request (`connectionId`, `previewHash`) and returns the explanation, the draft and its problems |
| `POST /api/v1/workflows/workflow/validate` | Checks a workflow in the shape of a create request and returns its problems; saves nothing |

A request has `kind` (`0` workflow, `1` fix, `2` form, `3` app), `instruction`, `current` (the editor's content), and for a fix `occurrenceId` and `stepKey`. A retry adds `previousDraft` and `problems`.

## MCP

`validate_workflow` checks a workflow definition (`steps`, `edges`, `name`, `inputSchema`, `cronExpression`) with the rules of a save and returns `{ valid, problems }`. It changes nothing and is marked read-only, so a client that drafts workflows itself can check a draft before it calls `create_workflow` or `update_workflow`. See [MCP Server](25-mcp-server.md).

## Permissions

| Action | Needs |
|--------|-------|
| Draft a workflow, form or app page | `AiAssistantManagement.Use` and `WorkflowManagement.Detail` |
| Fix a failed step | `AiAssistantManagement.Use` and `ScheduledJobManagement.Detail` (the button also needs `WorkflowManagement.Update`) |
| Validate a workflow | `WorkflowManagement.Detail` |
| Save what you accepted | The usual permission of that editor |

## Related Topics

- [AI Worker and connections](35-ai-worker.md)
- [AI Assistant](36-ai-assistant.md)
- [Workflows](20-workflows.md)
- [Apps](57-apps.md)
