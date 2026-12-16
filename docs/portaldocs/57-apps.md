---
id: apps
title: "Apps"
sidebar_label: "Apps"
sidebar_position: 139.5
description: "Build a small internal tool on top of your workflows: forms, buttons, tables, charts, values and run lists on one page, published at its own address, open to anyone, signed-in users or chosen roles."
keywords: [milvaion apps, app builder, internal tools, workflow ui, dashboard, retool alternative, windmill apps]
---

# Apps

An **app** is a page made of components that run your workflows and show what they made: a form that starts a refund, a button that re-syncs a customer, a table of the latest results, a chart of a counter, the last ten runs. You build it by dragging components onto a grid; no code. People use it at its own address, without opening Milvaion's dashboard.

Open **Apps** in the sidebar → **New app**, give it a name, and the designer opens.

## The Designer

The designer has three parts:

- **Components** on the left. Drag one onto the page, or click it to add it at the end.
- **The page** in the middle: a grid of **12 columns**. Components sit side by side while their widths fit in a row; drag them to reorder them; **−** and **+** change the width. On phones every component takes a full row.
- **Settings** on the right: click a component to open its settings in a panel.

**Preview** shows the saved app as visitors see it; forms and buttons really start runs there. **Settings** holds the name, who may open the app, whether it is published and its address. **Save** checks the page: a component that is not ready (a form without a workflow, a chart without values) is marked and the save is refused until it is fixed.

## Components

| Component | Shows | Settings |
|---|---|---|
| **Text** | A heading, a paragraph or a note. | Text, style. |
| **Form** | The input form of a workflow; sending it starts a run. | Workflow, button text, confirmation question, wait for the result, result path. |
| **Button** | A button that starts a workflow with a fixed input. | Workflow, button text, input (a JSON object), confirmation question, wait for the result, result path. |
| **Table** | Rows of data. | Data source, path, columns. |
| **Chart** | A bar, line or pie chart of rows. | Data source, path, chart type, the label key and 1 to 8 value keys. |
| **Value** | One value of the [key/value store](./workflows#kv-nodes), large. | Namespace, key, path. |
| **Run list** | The latest runs of a workflow with their state and duration. | Workflow, how many (1 to 50). |

Every component can have a **title** shown above it.

The form of a **Form** component comes from the workflow's input schema, the same way as a [form trigger](./forms-and-chat#forms). With **Wait for the result** on, the page waits for the run (up to 60 seconds, 30 by default) and shows its result; without it the visitor is told the run started. A run that takes longer keeps going and shows up in the run list.

### Where Tables and Charts Get Their Data

| Source | Rows |
|---|---|
| **Latest run of a workflow** | The results of the workflow's latest completed run. |
| **Result of a form or button** | What a form or button of the same page got back, once it ran. |
| **Key/value store** | A value of the key/value store (a list of rows, typically written by a workflow). |

The **path** picks a part of the data, as keys joined with dots: `items`, `order.lines`. For the results of a run, which are keyed by step, the path is looked for in each step's result in turn, so `rows` finds the `rows` of whichever step made them. Rows are a list of objects; a list of plain values becomes a `value` column, and an object with a list in it shows that list.

After a form or a button runs, the page reads again the components that show its result, its workflow's run list and its workflow's latest run. Each component with data also has a refresh button.

## Publishing and Access

An app has its own address, `https://<milvaion>/a/<token>`. The address is shown **once**, when the app is made; copy it then. **Settings → New address** makes another one and stops the old one at once.

| Setting | Meaning |
|---|---|
| **Published** | The address answers only while the app is published. A new app starts as a draft. |
| **Who can open it** | **Anyone with the address**; **Signed-in users** of this Milvaion; or **Users with a role**: one of the roles you list, held in the whole instance or in the app's project. |
| **Sites that may embed it** | Up to 20 origins (such as `https://intranet.example.com`) that may show the app in a frame. Empty allows any site. |

A visitor who must sign in sees a **Sign in** button and comes back to the app afterwards.

Add `?embed=1` to the address to drop the header and margins, for example inside a frame on your intranet:

```html
<iframe src="https://<milvaion>/a/<token>?embed=1" title="Refunds" style="width:100%;min-height:600px;border:0"></iframe>
```

The address dialog shows this line ready to copy.

## Security

- The address is the key of a public app. Treat it like a password and make a new one when it leaks.
- Visitors only reach what the page shows: the input of a button stays on the server, runs are only started for the page's own forms and buttons, and a result is only read for a run the app started.
- Each app may start 120 runs a minute, and the public calls are rate limited like webhooks.
- Every run is a normal run of its workflow: it shows in **Runs** with the reason `App '<name>'`.
- Building apps uses the workflow permissions: listing and opening apps needs workflow **List** and **Detail**, making, changing and deleting them needs **Create**, **Update** and **Delete**, and running forms and buttons in the preview needs **Trigger**.

## Git Sync

With Git sync turned on for a project, every app is a file in the `apps` folder, named after the app, next to the `workflows` folder:

```json
{
  "kind": "app",
  "id": "5c2e...",
  "name": "Refunds desk",
  "access": "Roles",
  "roles": ["Support"],
  "allowedOrigins": ["https://intranet.example.com"],
  "isPublished": true,
  "definition": {
    "components": [
      { "id": "refund", "type": "form", "workflowId": "c41b...", "label": "Send", "width": 6 }
    ]
  }
}
```

A pull checks the page as the designer does and refuses an app whose workflows are neither in the repository nor on the server. Apps are applied after their workflows. The address is never in the file: an app made by a pull gets an address nobody has seen, so open the app's settings and make a new one to share it.

## MCP Tools

The [MCP server](./mcp-server) offers `list_apps`, `get_app`, `create_app`, `update_app`, `rotate_app_address` and `delete_app`, so an assistant can build an app for you: describe the page and it writes the components.

## Related Topics

- [Forms and Chat](./forms-and-chat): a single public form or chat for one workflow
- [Workflow Endpoints](./workflow-endpoints): a workflow as an HTTP API
- [KV nodes](./workflows#kv-nodes): values that tables, charts and value components read
