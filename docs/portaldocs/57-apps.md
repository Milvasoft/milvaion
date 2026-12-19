---
id: apps
title: "Apps"
sidebar_label: "Apps"
sidebar_position: 139.5
description: "Build an internal tool or a whole site on top of your workflows: forms, buttons, tables, charts, values, run lists and your own HTML and JavaScript on one page, published at its own address, open to anyone, signed-in users or chosen roles."
keywords: [fulow apps, app builder, internal tools, workflow ui, dashboard, retool alternative, windmill apps, custom javascript, html app, full code app]
---

# Apps

An **app** is a page made of components that run your workflows and jobs and show what they made: a form that starts a refund, a button that re-syncs a customer, a table of the latest results, a chart of a counter, the last ten runs. You build it by dragging components onto a grid, with no code; where the ready components are not enough, a **Code** component runs your own HTML, CSS and JavaScript, up to a whole site. People use it at its own address, without opening Fulow's dashboard.

Open **Apps** in the sidebar → **New app**, give it a name, and the designer opens.

## The Designer

The designer has three parts:

- **Components** on the left. Drag one to any place on the page, or click it to add it at the bottom.
- **The page** in the middle, shown as visitors see it, on a grid of **12 columns** and rows of 40 pixels. Drag a component anywhere: it stays where you drop it, empty space included, and the components in its way move down. Drag its **left, right or bottom edge** or a **bottom corner** to resize it. With a component focused, the arrow keys move it and **Shift** with the arrows resizes it; **Delete** removes it, as does the bin in its toolbar. On phones the components stack in reading order, top to bottom and left to right.
- **Settings** on the right: click a component to open its settings in a panel.

The page in the designer is the page visitors get, with the data of the saved app; forms and buttons take no input there, so open the published app with **Open app** to try them. **Settings** holds the name, who may open the app, whether it is published and its address. **Publish** saves a draft and opens it at its address. **Save** (shown as **Deploy** once the app is published, since the changes go live with it) checks the page: a component that is not ready (a form without a workflow, a chart without values) is marked and the save is refused until it is fixed.

## Components

| Component | Shows | Settings |
|---|---|---|
| **Text** | A heading, a paragraph or a note. | Text, style. |
| **Form** | The input form of a workflow or a job; sending it starts a run. | Workflow or job, button text, confirmation question, wait for the result, result path. |
| **Button** | A button that starts a workflow or a job with a fixed input. | Workflow or job, button text, input (a JSON object), confirmation question, wait for the result, result path. |
| **Table** | Rows of data. | Data source, path, columns. |
| **Chart** | A bar, line or pie chart of rows. | Data source, path, chart type, the label key and 1 to 8 value keys. |
| **Value** | One value of the [key/value store](./workflows#kv-nodes), large. | Namespace, key, path. |
| **Run list** | The latest runs of a workflow or a job with their state and duration. | Workflow or job, how many (1 to 50). |
| **Code** | Your own HTML, CSS and JavaScript. | Code, workflow or job, actions, data source, path. |

Every component can have a **title** shown above it and is 1 to 30 rows tall; what does not fit scrolls inside it. With **Grow with the content** on, it starts at that height on the page and grows when its content is taller, moving the components under it down.

The form of a **Form** component comes from the workflow's input schema, the same way as a [form trigger](./forms-and-chat#forms). With **Wait for the result** on, the page waits for the run (up to 60 seconds, 30 by default) and shows its result; without it the visitor is told the run started. A run that takes longer keeps going and shows up in the run list.

### Jobs instead of workflows

Forms, buttons, run lists, code, code actions and the **Latest run** data source can also name a standalone **job** instead of a workflow: the picker lists both, each marked. A job run from an app is a normal run of the job, with the reason `App '<name>'`, and its result is what the job returned.

- A **button** sends its input over the job's saved data key by key: `{"parameters": {"message": "hi"}}` changes only `parameters` and keeps the other keys. The saved data of the job does not change.
- A **form** for a job asks for the top-level text, number and yes/no keys of the job's saved data. Numbers and yes/no start at the saved value; text fields start empty, because job data can hold values the page must not show, and an empty answer keeps the saved value. Lists and objects always keep the saved value.
- Jobs of workflow steps and jobs of other schedulers are not listed: they cannot be started from a page.

### Where Tables and Charts Get Their Data

| Source | Rows |
|---|---|
| **Latest run of a workflow or a job** | The results of its latest completed run. |
| **Result of a form or button** | What a form or button of the same page got back, once it ran. |
| **Key/value store** | A value of the key/value store (a list of rows, typically written by a workflow). |
| **Fulow data** | A read-only Fulow tool with fixed arguments: job statistics, runs, failures, workers, queues, a log summary, the latest report. It runs as the person who opens the app, with that person's permissions, so someone who may not read the data gets an error instead. A public app has nobody signed in and cannot show it. Results are kept for a minute per person. The [assistant](36-ai-assistant.md#tables-and-charts) makes these when you pin a result it showed. |

The **path** picks a part of the data, as keys joined with dots: `items`, `order.lines`. For the results of a run, which are keyed by step, the path is looked for in each step's result in turn, so `rows` finds the `rows` of whichever step made them. Rows are a list of objects; a list of plain values becomes a `value` column, and an object with a list in it shows that list.

After a form or a button runs, the page reads again the components that show its result, the run list and latest run of its workflow or job. Each component with data also has a refresh button.

## Code Components

A **Code** component is a page of your own inside the app: any HTML, `<style>` and `<script>`, up to 100,000 characters. Use it for what the ready components cannot do, or make the whole app one Code component at full width and write a site with it. Libraries load from a CDN with `<script src="…">` (React, Vue, Chart.js, Alpine and so on).

The code runs in a sandboxed frame of its own: it cannot read the Fulow page, its cookies, its storage or the visitor's session, and it cannot move the page somewhere else. It talks to the app only through `fulow`:

| Call | Does |
|---|---|
| `fulow.onData(data => …)` | Gets the data of the component's **data source** (the same sources as tables: the latest run of a workflow, the result of a form, button or other code on the page, a key/value value), now and after every refresh. `fulow.data` holds the latest. |
| `await fulow.run(input)` | Starts the component's **workflow** with `input` as its input and gives its result. Fails with the error when the run fails. |
| `await fulow.run('name', input)` | Starts the **action** with that name: another workflow of the component. |
| `fulow.refresh()` | Reads the data source again. |

```html
<button id="sync">Sync customers</button>
<ul id="list"></ul>

<script>
  fulow.onData((customers) => {
    document.getElementById('list').innerHTML = customers.map((c) => `<li>${c.name}</li>`).join('')
  })

  document.getElementById('sync').onclick = async () => {
    await fulow.run('sync', { full: true })
    fulow.refresh()
  }
</script>
```

The code can only start the workflows chosen in its settings, with the same 120 runs a minute as the rest of the app. **Wait for the result** applies to its own workflow; each action waits by default and can be set not to, in which case `fulow.run` gives the run's id. The frame fills the component, or with **Grow with the content** is as tall as its content, and it gets the page's colours as CSS variables (`--fulow-text`, `--fulow-muted`, `--fulow-background`, `--fulow-surface`, `--fulow-border`, `--fulow-accent`).

### The Code Editor

**Open the editor with a live preview** opens the code over the whole window, with the page as visitors see it on the right and its console under it: `console.log`, warnings, errors and the line they happened on. The preview reloads when you stop typing; runs and data in it use the saved app, so save after adding a workflow or an action. **Start from a template** gives a working start: an empty page, a table with a filter, a form that runs the workflow, or a chart.

The editor is the same in every code field of Fulow (scripts, SQL, JSON, HTML, YAML):

| Key | Does |
|---|---|
| `Ctrl+F` | Find and replace, with case, word and regular expression options. |
| `Shift+Alt+F` | Formats JavaScript, TypeScript, HTML (with its script and style), CSS, JSON, YAML and Markdown. The format button in the corner does the same. |
| `Ctrl+Space` | Completions; in Code components also `fulow.run`, `fulow.onData` and the component's actions. |
| `Ctrl+Click`, `Alt+Drag` | More cursors, rectangular selection. |
| `Ctrl+/` | Comments out the lines. |
| `Ctrl+D` | Selects the next match of the selection. |

Syntax errors are underlined and marked in the gutter as you type, for JavaScript, TypeScript, JSON, CSS, YAML, Python, XML, Java, Go and C#. The corner button opens any code field over the whole window; `Escape` closes it. In a workflow step the big editor has the test beside the code: **Test step** runs it and shows its result, its error and a link to its logs.

## Publishing and Access

An app has its own address, `https://<fulow>/a/<token>`. The address is shown **once**, when the app is made; copy it then. **Settings → New address** makes another one and stops the old one at once.

| Setting | Meaning |
|---|---|
| **Published** | The address answers only while the app is published. A new app starts as a draft. |
| **Use the whole window** | The page has no name on top, frames or margins, like an app of its own. A single component, such as a Code component with your own page, fills the window. In the definition: `"fullPage": true` beside `components`. |
| **Who can open it** | **Anyone with the address**; **Signed-in users** of this Fulow; or **Users with a role**: one of the roles you list, held in the whole instance or in the app's project. |
| **Sites that may embed it** | Up to 20 origins (such as `https://intranet.example.com`) that may show the app in a frame. Empty allows any site. |

A visitor who must sign in sees a **Sign in** button and comes back to the app afterwards.

Add `?embed=1` to the address to drop the header and margins, for example inside a frame on your intranet:

```html
<iframe src="https://<fulow>/a/<token>?embed=1" title="Refunds" style="width:100%;min-height:600px;border:0"></iframe>
```

The address dialog shows this line ready to copy.

## Security

- The address is the key of a public app. Treat it like a password and make a new one when it leaks.
- Visitors only reach what the page shows: the input of a button stays on the server, runs are only started for the page's own forms, buttons and the workflows and jobs its code components name, and a result is only read for a run the app started.
- The code of a Code component runs in a sandboxed frame with an origin of its own; it has no access to the page or the session, so even code on a public app cannot act as the visitor.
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
      { "id": "refund", "type": "form", "workflowId": "c41b...", "label": "Send", "x": 0, "y": 0, "width": 6, "height": 7 }
    ]
  }
}
```

A pull checks the page as the designer does and refuses an app whose workflows or jobs are neither in the repository nor on the server. Apps are applied after their workflows. The address is never in the file: an app made by a pull gets an address nobody has seen, so open the app's settings and make a new one to share it.

## MCP Tools

The [MCP server](./mcp-server) offers `list_apps`, `get_app`, `create_app`, `update_app`, `rotate_app_address` and `delete_app`, so an assistant can build an app for you: describe the page and it writes the components.

## Related Topics

- [Forms and Chat](./forms-and-chat): a single public form or chat for one workflow
- [Workflow Endpoints](./workflow-endpoints): a workflow as an HTTP API
- [KV nodes](./workflows#kv-nodes): values that tables, charts and value components read
