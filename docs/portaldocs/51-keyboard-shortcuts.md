---
id: keyboard-shortcuts
title: "Keyboard Shortcuts"
sidebar_label: "Keyboard Shortcuts"
sidebar_position: 141
description: "Find any job, workflow, worker, trigger, connection or knowledge base with the command palette (Ctrl+K), and move around the dashboard from the keyboard."
keywords: [milvaion shortcuts, command palette, ctrl+k, global search, keyboard navigation, dashboard search]
---

# Keyboard Shortcuts

The dashboard can be used from the keyboard. The quickest way to anything is the **command palette**: press `Ctrl+K` (`⌘K` on a Mac) on any page, type a few letters and press `Enter`.

Press `?` on any page to see every shortcut.

## Command Palette

The palette is one search box for three things:

| Group | What it finds |
|-------|---------------|
| **Records** | Jobs, workflows, workers, workflow triggers, AI connections, app connections and knowledge bases of the current project, by name |
| **Pages** | Every page of the menu and every section of Settings |
| **Actions** | New job, new workflow, switch project, switch the theme, open the assistant; in the workflow builder also *add a step to this workflow* |

With an empty box it shows the last five records you opened in this project under **Recent**.

Records are searched as you type, from two letters on, and the names that start with what you typed come first. You only see the kinds of records your role may list, so a user without the *AI connections* permission never sees AI connections in the results. The search does not look inside job data, run results or documents; for the content of a knowledge base use its own search box.

Opening a record goes to its page: a job or a workflow opens its detail page, a trigger opens the **Triggers** tab of its workflow, an AI or app connection opens its edit form, and a knowledge base opens its documents.

The palette can also be opened with the search button under the logo in the sidebar.

### Moving in the Palette

| Key | Action |
|-----|--------|
| `↑` / `↓` | Move the selection; it wraps around at the ends |
| `Enter` | Open the selected item |
| `Ctrl+Enter` | Open the selected record or page in a new tab |
| `Esc` | Close the palette |

## All Shortcuts

On a Mac use `⌘` instead of `Ctrl`.

### General

| Shortcut | Action |
|----------|--------|
| `Ctrl+K` | Open or close the command palette (outside the workflow builder) |
| `Ctrl+Shift+K` | Open or close the command palette on every page, the workflow builder included |
| `/` | Put the cursor in the search box of the page |
| `?` | Show all shortcuts |
| `Esc` | Close a dialog or panel |

### Go To

Press `G`, then within a second one of these letters:

| Shortcut | Goes to |
|----------|---------|
| `G` then `D` | Dashboard |
| `G` then `J` | Jobs |
| `G` then `W` | Workflows |
| `G` then `R` | Executions |
| `G` then `S` | Settings |

### Workflow Builder

Inside the builder `Ctrl+K` keeps opening the add-step panel. Use `Ctrl+Shift+K` there for the command palette.

| Shortcut | Action |
|----------|--------|
| `Ctrl+K` | Open the add-step panel |
| `Ctrl+S` | Save, as a draft for an existing workflow |
| `Ctrl+Z` | Undo |
| `Ctrl+Shift+Z` or `Ctrl+Y` | Redo |
| `Ctrl+C` / `Ctrl+V` | Copy and paste the selected step |
| `Ctrl+D` | Duplicate the selected step |
| `Enter` | Write in the selected note |
| `Delete` or `Backspace` | Delete the selected steps, notes and edges |

See [Workflows](./workflows) for the builder itself.

## When Shortcuts Do Not Fire

Shortcuts without `Ctrl` or `⌘` (`/`, `?` and the `G` combinations) do nothing while the cursor is in a text field, a list or an editor, and while a dialog is open, so typing a `g` or a `/` into a field never moves you away. `Ctrl+K` and `Ctrl+Shift+K` work everywhere.

In Firefox `Ctrl+Shift+K` also opens the browser's Web Console, and the page may not be able to stop it. Use `Ctrl+K` or the search button there; in the workflow builder the search button opens the palette too.

## Search API

The palette uses one endpoint, which other tools can call with the same rules:

```http
GET /api/v1/search?term=order&limit=5
Authorization: Bearer <token or API key>
X-Project-Id: <project>
```

| Parameter | Meaning |
|-----------|---------|
| `term` | Text to look for in names; shorter than two characters returns nothing |
| `limit` | Most hits of each kind, 1 to 10, default 5 |

Each hit has `type` (`job`, `workflow`, `worker`, `trigger`, `aiConnection`, `connector` or `knowledgeBase`), `id`, `name`, `subtitle` and `url`, the dashboard path that opens it. Only the kinds the caller may list are searched, inside the project of the request.
