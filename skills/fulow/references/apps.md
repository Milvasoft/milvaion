# Apps

An app is a page at its own address: forms and buttons that start workflows or jobs, and tables, charts, values, run lists and code that show their results. Build one with `create_app` / `update_app` (`definitionJson`).

## Definition

```json
{
  "components": [
    { "id": "title", "type": "text", "text": "Refunds desk", "variant": "heading", "x": 0, "y": 0, "width": 12, "height": 2 },
    { "id": "refund", "type": "form", "workflowId": "<id>", "label": "Send", "waitForResult": true, "x": 0, "y": 2, "width": 6, "height": 7 },
    { "id": "result", "type": "table", "title": "Result", "source": { "kind": "component", "componentId": "refund" }, "path": "rows", "x": 6, "y": 2, "width": 6, "height": 7 },
    { "id": "recent", "type": "runs", "workflowId": "<id>", "limit": 10, "x": 0, "y": 9, "width": 12, "height": 6, "autoHeight": true }
  ]
}
```

## Layout

- A 12-column grid. `x` is the column (0-11), `y` the row (from 0), `width` 1-12 (`x + width` at most 12), `height` 1-30 rows of 40 px.
- Components must not overlap. Without `x` and `y` they follow each other in order.
- `autoHeight: true` lets a component grow with its content.
- Phones show one column in reading order (by `y`, then `x`).
- At most 100 components.
- `"fullPage": true` beside `components` opens the page without its name, frames and margins; a single component (a `code` page, say) fills the window.

## Component types

| type | Fields |
|---|---|
| `text` | `text`, `variant`: heading, body or note |
| `form` | `workflowId` or `jobId`, `label`, `confirm`, `waitForResult`, `timeoutSeconds`, `path` |
| `button` | `workflowId` or `jobId`, `label`, `confirm`, `input` (fixed JSON object), `waitForResult`, `timeoutSeconds`, `path` |
| `table` | `source`, `path`, `columns` |
| `chart` | `source`, `path`, `chartType`: bar, line or pie, `xField`, `yFields` (1-8) |
| `kv` | `namespace`, `key`, `path` |
| `runs` | `workflowId` or `jobId`, `limit` 1-50 |
| `code` | `code` (HTML, CSS, JS), `workflowId` or `jobId`, `source`, `path`, `actions`: [{ `name`, `workflowId` or `jobId`, `waitForResult`, `timeoutSeconds` }] |

Every component may have a `title`. Form, button, runs and code name a workflow or a standalone job, never both.

## Data sources

| source | Rows |
|---|---|
| `{ "kind": "lastRun", "workflowId": "<id>" }` (or `jobId`) | Results of the latest completed run. |
| `{ "kind": "component", "componentId": "<id>" }` | What a form, button or code component of the page got back. |
| `{ "kind": "kv", "namespace": "...", "key": "..." }` | A value of the key/value store. |

`path` picks part of the data with dots (`items`, `order.lines`). For run results it is looked for in each step's result in turn.

## Jobs on a page

A button's `input` for a job is merged over the job's saved data key by key; the saved data does not change. A form for a job asks for the job data's top-level text, number and yes/no keys; an empty text answer keeps the saved value.

## Access

`access`: Public (anyone with the address), SignedIn, or Roles (with `roles`). `create_app` returns the address once; pass it on. `rotate_app_address` makes a new one and breaks the old.
