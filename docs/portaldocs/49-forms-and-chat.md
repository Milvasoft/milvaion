---
id: forms-and-chat
title: "Forms and Chat"
sidebar_label: "Forms and Chat"
sidebar_position: 139
description: "Let anyone with a link start a workflow from a public form, or talk to it on a chat page or a chat widget on your own site. No sign-in, no code."
keywords: [milvaion form trigger, chat trigger, chat widget, public form, chatbot, workflow chat, embed chat]
---

# Forms and Chat

Two trigger kinds give a workflow a public page that needs no Milvaion account:

- **Form**: a page with the fields of the workflow's input. Each submission starts a run.
- **Chat**: a chat page, and a widget for your own site. Each message starts a run, and the reply of the run is shown as the answer.

Both are reached with a secret link: whoever has the link can use the page. Rotate the link to shut out everyone who had the old one.

## Creating a Form or Chat

Open the workflow → **Triggers** → **Add trigger**, and pick **Form** or **Chat**.

| Field | Form | Chat | Meaning |
|---|---|---|---|
| Title | ✓ | ✓ | Shown at the top of the page and in the browser tab. |
| Description | ✓ | ✓ | A line under the title. |
| Submit label | ✓ | | Text of the send button. |
| Success message | ✓ | | Shown after a submission. |
| Welcome | | ✓ | The first message of the chat. |
| Placeholder | | ✓ | Hint in the message box. |
| Message field | | ✓ | Input field that receives the visitor's message. Default `message`. |
| Session field | | ✓ | Input field that receives the conversation id. Default `session`. |
| Reply field | | ✓ | Field of the result read as the answer. Default `text`. |
| Layout | ✓ | | Steps, sections, columns and the order of the fields; file fields and conditional fields. See [Designing the Form](#designing-the-form). |
| Wait for the result | ✓ | | The page waits for the run and shows its result instead of only the success message. |
| Result path | ✓ | | With **Wait for the result**: the part of the result to show, as keys joined with dots (`summary.text`). Empty shows the whole result. |
| Wait (seconds) | ✓ | ✓ | How long a page waits for the run. Default 30 for a form, 60 for a chat. |
| Allowed sites | ✓ | ✓ | Up to 20 origins (such as `https://example.com`) that may use the page from their own pages. Empty allows any site. |
| Rate limit | ✓ | ✓ | Runs per minute the link may start. |

After saving, the dialog shows the page address with copy and open buttons:

- Form: `https://<milvaion>/f/<token>`
- Chat: `https://<milvaion>/c/<token>`

Add `?embed=1` to drop the outer margins and the header, for example inside your own page layout.

## Forms

The form's fields come from the workflow's **input schema** (workflow settings):

| Schema | Field on the page |
|---|---|
| `string` | Text box; a text area for `maxLength` over 200 or `x-multiline` |
| `string` with `enum` | Drop-down |
| `string` with `format: date-time` | Date and time picker (sent as ISO 8601) |
| `number`, `integer` | Number box (with `minimum`/`maximum`) |
| `boolean` | Checkbox |
| `object`, `array` | JSON box |

`required`, length, range and `pattern` rules are checked on the page and again on the server. The submission becomes the run input. Without a layout every field is shown in one column, in the order of the schema.

By default a form does not wait for the run: the visitor sees the success message as soon as the run is started. Turn on **Wait for the result** to show what the run made: the page waits up to the wait time and shows the result (the **result path** of it, when set) as a text, a list of values or JSON. A run that takes longer keeps going; the visitor is told it is still running.

### Designing the Form

Under the form's settings, **Design** opens the form designer on the right. Its **Design** tab arranges the fields of the input schema, its **Preview** tab shows the form as visitors see it.

- **Steps**: up to 10. A form with more than one step shows a step bar and **Next** and **Back** buttons; each step's fields are checked before the next step opens.
- **Sections**: each with a title, a description and 1 to 4 **columns**. A field may span several columns.
- **Field order**: drag fields from the list of unplaced fields into a section, or between sections and steps. Fields left out are not shown; required ones must be placed.
- **Conditional fields**: **Show when** shows a field only when another field *is* or *is not* a value, *is filled* or *is empty*. A hidden field is not sent, and its `required` rule does not apply.
- **File fields**: set a `string` field's control to **File** to make it an upload. Choose the accepted types (such as `.pdf,image/*`) and the largest size (1 to 100 MB, 10 by default).

An uploaded file goes into the [file store](./files) before the form is sent; the field's value in the run input is its `milvaion://` reference, which steps read like any other stored file. Uploads are kept for 7 days unless a run keeps them longer, and a form only accepts files uploaded through its own page within the last day.

## Chat

Each message starts a run with this input:

```json
{ "message": "What are your opening hours?", "session": "c1f0…" }
```

The session id is kept in the visitor's browser, so all messages of one visitor share it. The page waits for the run and shows the **reply field** of its last step (`text` by default; a step whose result is a plain string is used as it is). When the run takes longer than the wait time, the page keeps asking until it ends.

A typical chat workflow is a single **Agent** node with:

- a [knowledge base](./knowledge-bases) tool, so it answers from your documents, and
- **memory** keyed on `session`, so it remembers the conversation.

## Chat Widget for Your Site

Put one line on any page of your site:

```html
<script src="https://<milvaion>/milvaion-chat.js" data-token="<token>" data-title="Support" async></script>
```

| Attribute | Meaning |
|---|---|
| `data-token` | The chat's token (required). |
| `data-title` | Title of the panel. |
| `data-color` | Accent colour, for example `#3D45AA`. |
| `data-position` | `left` for the bottom-left corner; bottom-right otherwise. |
| `data-api` | The API's address, when it is not served at the same address as the script. |

The widget is a floating button that opens a chat panel. It uses no iframe and has no dependencies; its styles are isolated from your site's. It speaks the visitor's language (English, Turkish, French, Japanese, Chinese) and follows their light or dark setting. The trigger dialog shows the exact line to copy, `data-api` included when needed.

Put your site's origin in **Allowed sites**: requests from other sites are then refused.

## Security

- The token in the link is the only key. Treat it like a password; rotate it when it leaks.
- Pages and the widget are rate limited, and each trigger has its own runs-per-minute limit.
- Every run is a normal run: it shows in **Runs**, with its input, and counts toward AI usage.
- Visitors never see anything but the reply: no run ids, logs or other steps.
- File uploads are checked against the field's types and size before they are stored, and a submission may only name files uploaded through the same form.

## Related Topics

- [Workflows](./workflows): input schema, Agent nodes, other triggers
- [Knowledge Bases](./knowledge-bases): answers from your documents, conversation memory
- [Workflow Endpoints](./workflow-endpoints): the same workflow as an HTTP API
- [Apps](./apps): pages of forms, buttons, tables and charts over several workflows
- [Files](./files): where uploaded files are kept
