---
id: connectors
title: "Connectors"
sidebar_label: "Connectors"
sidebar_position: 129
description: "Call Gmail, Google Calendar, WhatsApp, Instagram, Discord, Notion, Stripe, Crewhall, Supabase, Cloud Firestore, Slack, Teams, Telegram, Google Chat, Google Sheets, GitHub, Jira, HubSpot, Airtable, Shopify, Linear, Trello, Outlook, OneDrive, Azure DevOps, GitLab, Google Drive, Todoist, YouTube or any HTTP API from jobs and workflows, sign in with Google, Meta or Microsoft, and start workflows from new items or service webhooks."
keywords: [fulow connectors, slack job, jira job, github job, gmail workflow, whatsapp workflow, instagram workflow, stripe webhook, oauth sign-in, openapi import, workflow integrations]
---

# Connectors

A connector is a set of ready-made actions of one service. An action is run by the [HTTP worker](14-http-worker.md), so no extra worker is needed. Use the HTTP worker of version 2.0 or later.

Built in: **Gmail, Google Calendar, WhatsApp, Instagram, Discord, Notion, Stripe, Crewhall, Supabase, Cloud Firestore, Slack, Microsoft Teams, Telegram, Google Chat, Google Sheets, GitHub, Jira, HubSpot, Airtable, Shopify, Linear, Trello, Outlook, OneDrive, Azure DevOps, GitLab, Google Drive, Todoist, YouTube** and a generic **webhook**. Connectors are JSON definitions; an [imported OpenAPI document](#importing-an-openapi-document) adds one of your own.

## Built-in Connectors

| Connector (key) | Actions | Triggers | Authentication |
|-----------------|---------|----------|----------------|
| Gmail (`gmail`) | `sendMessage`, `listMessages`, `getMessage` | `newMessages` (new e-mail) | Sign in with Google, OAuth refresh token, or bearer token |
| Google Calendar (`google-calendar`) | `listEvents`, `createEvent` | | Sign in with Google, OAuth refresh token, or bearer token |
| WhatsApp (`whatsapp`) | `sendText`, `sendTemplate` (WhatsApp Cloud API) | | Sign in with Facebook (Meta), or bearer token. Settings: phone number id, Graph version |
| Instagram (`instagram`) | `listMedia`, `listComments`, `replyToComment` | `newComments` (new comment on a post), `newMedia` (new post) | Sign in with Facebook (Meta), or bearer token. Setting: Graph version |
| Discord (`discord`) | `sendMessage` | | The webhook address is the secret |
| Notion (`notion`) | `createPage` | | Bearer integration token. Setting: Notion version |
| Stripe (`stripe`) | `listCharges`, `createCustomer` | `newCharges` (new charge) | Bearer secret key |
| Crewhall (`crewhall`) | `sendMessage`, `createCard`, `createEvent`, `addTableRow`, `listTableRows`, `createContact` | `newTableRows` (new table row) | Personal access token (see [Crewhall](#crewhall)) |
| Supabase (`supabase`) | `insertRows`, `upsertRows`, `updateRows`, `deleteRows`, `selectRows`, `callFunction` | | Secret API key (see [Databases](#databases)) |
| Cloud Firestore (`firestore`) | `createDocument`, `setDocument`, `getDocument`, `listDocuments`, `deleteDocument` | | Sign in with Google, OAuth refresh token, or bearer token. Settings: project id, database id |
| Slack (`slack`) | `sendMessage`, `updateMessage` | | Bearer token |
| Microsoft Teams (`teams`) | `sendMessage` | | The webhook address is the secret |
| Telegram (`telegram`) | `sendMessage` | | Bot token |
| Google Chat (`google-chat`) | `sendMessage` | | The webhook address is the secret |
| Google Sheets (`google-sheets`) | `appendRows`, `readRange`, `updateRange` | | OAuth refresh token (see [Google Sheets](#google-sheets)) |
| GitHub (`github`) | `createIssue`, `addComment`, `getIssue`, `runWorkflow` | | Bearer token |
| Jira (`jira`) | `createIssue`, `addComment`, `getIssue`, `transitionIssue`, `listTransitions`, `assignIssue`, `searchIssues` | `newIssues` | API token (basic, with the e-mail setting) or personal access token |
| HubSpot (`hubspot`) | `createContact`, `updateContact`, `searchContacts`, `createDeal` | `newContacts` (new contact) | Private app token |
| Airtable (`airtable`) | `createRecord`, `updateRecord`, `listRecords` | `newRecords` (new record) | Personal access token |
| Shopify (`shopify`) | `listOrders`, `createCustomer`, `addTags`, `graphql` | `newOrders` (new order) | Admin API access token (see [Shopify](#shopify)). Setting: API version |
| Linear (`linear`) | `createIssue`, `addComment`, `listIssues` | `newIssues` (new issue) | Personal API key |
| Trello (`trello`) | `createCard`, `updateCard`, `addComment`, `listCards` | `newCards` (new card in a list) | Token. Setting: API key |
| Outlook (`outlook`) | `sendMessage`, `sendCustomMessage`, `listMessages`, `getMessage` | `newMessages` (new e-mail) | Sign in with Microsoft, OAuth refresh token, or bearer token |
| OneDrive (`onedrive`) | `listFiles`, `writeTextFile`, `createFolder`, `createLink` | `newFiles` (new file in a folder) | Sign in with Microsoft, OAuth refresh token, or bearer token |
| Azure DevOps (`azure-devops`) | `createWorkItem`, `updateWorkItem`, `addComment`, `getWorkItem`, `queryWorkItems`, `runPipeline` | `newWorkItems` (new work item) | Personal access token, or Microsoft Entra token. Setting: organization |
| GitLab (`gitlab`) | `createIssue`, `addIssueComment`, `addMergeRequestComment`, `listIssues`, `listMergeRequests`, `runPipeline` | `newIssues`, `newMergeRequests` | Access token |
| Google Drive (`google-drive`) | `listFiles`, `createFolder`, `createFile`, `writeTextFile`, `copyFile`, `shareFile` | `newFiles` (new file in a folder) | Sign in with Google, OAuth refresh token, or bearer token |
| Todoist (`todoist`) | `createTask`, `updateTask`, `completeTask`, `addComment`, `listTasks`, `findTasks` | `newTasks` (new task) | API token |
| YouTube (`youtube`) | `listVideos`, `getVideos`, `listComments`, `listChannelComments`, `replyToComment` | `newVideos`, `newComments` | API key (reads only), sign in with Google, OAuth refresh token, or bearer token |
| Webhook (`webhook`) | `post`, `put`, `get` | | None, bearer, basic or API key |

The **Catalog** on the **Settings → Connectors** page shows every action with its input and output schema.

Gmail's `sendMessage` takes `raw`: the whole RFC 2822 message (headers, a blank line, the text) in base64, for example `{{ base64("To: a@b.com\r\nSubject: Hi\r\n\r\nText") }}`. `threadId` adds it to a thread. A Stripe `402` answer is a permanent error; Meta's rate-limit codes are retried like other temporary errors.

## Connections

A connection tells a connector where to go and which secrets to send. Create one on the **Settings → Connectors** page.

- A connection belongs to a project. Jobs of that project use it by name.
- Credentials are kept in [project secrets](30-secret-references.md#dashboard-secrets-db). The connection holds their names only.
- The **+** next to a secret list adds a new secret without leaving the form: type its name and value, and it is created and chosen. This needs `SecretManagement.Create`. AI connections have the same shortcut.
- The base URL can be changed, for example for GitHub Enterprise. Teams and Google Chat have none: their webhook address is the secret.
- Jobs that use a disabled connection fail before they are sent to a worker.

Permissions: `ConnectorManagement.List`, `.Create`, `.Update` and `.Delete`, per project. A connection decides which secret is sent where, so creating one, or changing its address, authentication, settings or secrets, also needs `SecretManagement.Update`.

## Sign-in Connections (OAuth)

Gmail, Google Calendar, Google Drive and YouTube offer **Sign in with Google**, WhatsApp and Instagram **Sign in with Facebook**, Outlook and OneDrive **Sign in with Microsoft**. Nobody pastes a token: the user signs in to the service and Fulow keeps what it needs.

**What the administrator sets up.** Fulow ships no OAuth clients; each install registers its own at Google, Meta or Microsoft and puts it in `FulowConfig:Connectors:OAuth`:

```json
"Connectors": {
  "OAuth": {
    "CallbackBaseUrl": "https://fulow.example.com",
    "StateMinutes": 10,
    "Providers": {
      "google": { "ClientId": "...", "ClientSecret": "..." },
      "meta":   { "ClientId": "...", "ClientSecret": "..." },
      "microsoft": { "ClientId": "...", "ClientSecret": "..." }
    }
  }
}
```

| Setting | Meaning |
|---------|---------|
| `CallbackBaseUrl` | The public address of the API. Empty uses the address the sign-in was started on. |
| `StateMinutes` | How long a started sign-in can be finished (1 to 60). Default 10. |
| `Providers:<name>:ClientId`, `ClientSecret` | The client registered at the provider. Set the secret through an environment variable or a secret store, not in a file. A provider without a client id is not offered. |
| `AuthorizeUrl`, `TokenUrl`, `UserInfoUrl`, `AccountProperty` | Optional. `google`, `meta` and `microsoft` know their own addresses. For a Microsoft app of one organization, set `AuthorizeUrl` and `TokenUrl` with your tenant id in place of `common`. |

The redirect URI to register at the provider is `<CallbackBaseUrl>/api/v1/connectors/oauth/callback`. The connection form shows it. The provider addresses always come from this configuration, never from a connector definition, so an imported connector cannot send the client secret or a code elsewhere.

**Signing in.**

1. Create a connection and choose the sign-in authentication. Saving it opens the provider's sign-in page; **Sign in with …** on the connection does the same later. Starting a sign-in needs `ConnectorManagement.Update` and `SecretManagement.Update` (`POST /api/v1/connectors/connection/oauth/start`).
2. After the sign-in the provider returns to the callback. Fulow stores the refresh token (for Meta, a long-lived token) as a project secret named `connector-<connection>-oauth` and shows the account on the connection (**Signed in as …**).
3. When a job is sent, the API gets a short-lived access token and the HTTP worker receives only `Authorization: Bearer <access token>`. The worker never sees the refresh token or the client secret.
4. When the provider takes the access back, jobs that use the connection fail with "Sign in again" and the connection shows it. A new sign-in clears it.

Google treats Gmail's read scopes as restricted and its send scope as sensitive: an app used outside its own Workspace needs Google's verification. Meta needs App Review before accounts other than the app's own roles can use comments and messaging permissions.

## Using an action

Create a job of the HTTP worker (`HttpRequestSenderJob`) with this job data:

```json
{
  "connector": { "connection": "team-slack", "action": "sendMessage", "version": 1 },
  "input": { "channel": "#ops", "text": "Backup finished" }
}
```

Nothing else in the job data is read. Without `version` the newest version of the connector is used.

In a workflow, a Task step points to that job and its [input](20-workflows.md#step-keys-and-input) fills in the rest:

```json
{ "input": { "text": "Order {{ steps.order.result.id }} is ready" } }
```

The result of the job is the JSON of the response, so later steps can read `steps.notify.result.ts`. A response over 100 000 characters, or one that is not JSON, is returned as the HTTP worker's usual summary.

The request is built when the job is sent to a worker. Until then the job data, the logs and the dashboard hold the short form above. If the input does not match the action's schema, nothing is sent and the occurrence fails with the reason.

### Apps in the Workflow Builder

In the workflow builder, **Action in an app** in the add-step panel lists every connector of the catalog, built-in and imported, as a card with its logo. Picking one adds an [inline Task](20-workflows.md#inline-tasks) on the HTTP worker (`HttpRequestSenderJob`) with the connector's first action and its required inputs. The step panel then shows:

- **Connection**: a connection of that connector in the project, or **Add one** when there is none.
- **Action**: changing it resets the input to the new action's required fields.
- **Inputs**: each value fixed, or read from the run input or an earlier step with an expression.

The step's card shows the connection and the action, not the worker and job under them. When no HTTP worker is online the panel says so.

## Errors and retries

Each connector knows how its service reports errors, for example Slack's `"ok": false`. Errors that a retry cannot fix fail the job at once. Requests that only read are retried on timeouts, 429 and 5xx; others on 429 and 503 only, so that nothing is done twice. When a workflow step has a retry policy, that policy is used instead.

## What input cannot do

Input only fills in values. It cannot add headers or properties, change the host, leave the path, follow a redirect or bring in a `{{secret:…}}` reference; such a call is refused. The HTTP worker's [security settings](14-http-worker.md) apply to every request.

Whoever can create or trigger jobs in a project can use its connections with any input.

## Testing an action

On the **Settings → Connectors** page, the play button of a connection runs one action with the input you type, and shows the status and the result. The test sends the real request. It runs on the HTTP worker as an occurrence of the job **Connector tests**, which the page creates in the project the first time. That job never runs on its own. A test needs `ConnectorManagement.Update` and `ScheduledJobManagement.Trigger`, and an active HTTP worker.

The page also shows the job data that makes the same call, ready for a job or a workflow step.

## Importing an OpenAPI document

**Import OpenAPI** turns an OpenAPI 3 document into a connector of the project, with one action per operation. Upload the file (JSON or YAML) or give its address. Importing again under the same key adds a version; jobs keep the version they name.

- JSON or YAML. YAML anchors, aliases and tags other than the standard ones are refused, so a document cannot expand itself.
- An address is read only when it is public: private, loopback and link-local addresses are refused, and redirects are not followed.
- Up to 5 MB, 64 levels of nesting, 500 operations, 2 000 followed references and 20 000 schema parts once the references are inlined.
- A `$ref` must point into the document itself (`#/…`). A schema that contains itself is left open at that point.
- Path, query and header parameters and a JSON or form body become the input. Headers that HTTP or authentication own (`Authorization`, `Host`, `Cookie`, …) are left out.
- Security schemes become authentication choices: bearer and OAuth 2 as a bearer token, basic, and API keys.
- The first server becomes the base URL of new connections. The connection keeps its own copy, so a later version of the document cannot send the secrets elsewhere.
- Importing needs `ConnectorManagement.Create` and `SecretManagement.Update`. An imported connector can be deleted when no connection uses it.

## Connector Triggers

A workflow can start when an app has something new: a new e-mail, a new comment, a new Stripe charge. Add a **Polling** trigger on the workflow's triggers, choose **An app (connector)** as its source, then the connection and what to watch.

```json
{
  "intervalSeconds": 60,
  "source": "connector",
  "connector": { "connection": "support-gmail", "trigger": "newMessages", "input": { "query": "in:inbox is:unread" } }
}
```

| Field | Meaning |
|-------|---------|
| `connection` | A connection of the project. |
| `trigger` | A trigger of the connector: `gmail.newMessages`, `instagram.newComments`, `instagram.newMedia`, `stripe.newCharges`, `jira.newIssues` (issues matching a JQL, newest first). It names the list action and where the items and their ids are. |
| `action`, `itemsPath`, `idPath` | Instead of a trigger (**Another action…**): any action that returns a list, where the list is in the answer (`data`, `messages`; empty when the answer is the list) and where an item's id is. |
| `input` | Input of the action, laid over the trigger's own input. |
| `timeoutSeconds` | Seconds to wait for the answer, 1 to 120. Default 30. |

- The check runs in the API, not on the HTTP worker, with the connection's secrets or sign-in. It uses the guarded client of HTTP polling triggers: no link-local addresses (private ones only when allowed), no redirects, and a size limit on the answer. Connections that use a client-credentials or refresh-token scheme cannot be polled; use a sign-in or a token.
- The first check only notes the items that are there, so old items do not start runs. Later checks start one run for every item not seen before, oldest first, at most 50 per check; the rest start on the next check. Changing the settings starts over with a new first check.
- The event of each run is `{ item, connection, action }`. Without an input template it is the run's input, so the workflow reads `input.item`.
- A non-2xx answer fails the check with the service's own error message.
- Checks run every `intervalSeconds` (10 to 86 400).

Example: a Gmail `newMessages` trigger gives the message id; a step with `getMessage` reads the message.

## Service Webhooks

A [webhook trigger](20-workflows.md#webhook) can be set up for a service with **Sent by**. Fulow then checks that service's own signature instead of Fulow's and splits its deliveries into runs.

| Preset | Signing secret | What Fulow does |
|--------|----------------|--------------------|
| `meta` (WhatsApp, Instagram, Facebook pages) | The app secret | Answers Meta's verification request (`GET /hooks/<token>?hub.mode=subscribe&hub.verify_token=…&hub.challenge=…`) when the verify token equals the secret named in **Verify token (secret)**, else `403`. Checks `X-Hub-Signature-256`. Starts one run per change in `entry[].changes[]` (or `entry[].messaging[]`); the event name is the change's `field`. |
| `stripe` | The endpoint's signing secret (`whsec_…`) | Checks `Stripe-Signature` with a 5 minute tolerance. One run per event; the event name is its `type`. |
| `github` | The webhook secret | Checks `X-Hub-Signature-256`, answers `ping` without a run. One run per delivery; the event name is `X-GitHub-Event`. |
| `jira` (Cloud, Data Center 10+) | The webhook's secret | Checks `X-Hub-Signature`. One run per delivery; the event name is its `webhookEvent` (`jira:issue_created`, `jira:issue_updated`, `comment_created`…). |

```json
{ "preset": "meta", "verifyTokenSecret": "meta-verify", "events": ["comments", "messages"] }
```

- The signing secret is the trigger's secret and is required with a preset. Meta also needs the verify token secret.
- **Events that start a run** filters by event name, separated by commas. Empty takes every event; a name ending in `.*` takes all that start with it.
- A preset webhook answers at once with `{ runs, ignored, duplicates }`, since services retry slow answers. It has no response wait.
- An event that was already received starts nothing, so a service's retries do not run the workflow twice.
- The trigger page shows where to paste the address at the service.

## Jira

`transitionIssue` moves an issue (`transition` is a transition id; `listTransitions` lists the ones an issue can take). `assignIssue` takes an `accountId` (Cloud) or `name` (Data Center); empty unassigns. `searchIssues` runs JQL and returns `issues`.

Failed executions can open and close Jira issues by themselves: see [Jira issues of failed executions](08-reliability.md#jira-issues).

## Crewhall

Crewhall connections post to chats, add board cards, calendar events, table rows and contacts, and start a workflow on new table rows (for example form answers saved to a table).

- Set the connection's **base URL** to your Crewhall address, for example `https://crewhall.example.com`.
- In Crewhall, create a personal access token (`mhp_…`) on the **MCP and API** page of your Crewhall settings (Personal access tokens) and put it in the connection's secret. Give it the scopes of the actions you use: `chat:send`, `boards:write`, `calendar:write`, `tables:write`, `contacts:write`, and `hub:read` for `listTableRows` and the trigger. Actions run as the token's owner and reach only the spaces it can see.
- Ids (chat, board, column, calendar, table) are the last part of the item's address in Crewhall.
- `sendMessage` sends a new client message id with each request, so Crewhall drops a duplicate when the worker retries it.
- `createEvent` takes `start` and `end` as ISO 8601 times with an offset (`2026-12-20T10:00:00+03:00`), or as dates for an all-day event, where `end` is the day after the last day.
- `addTableRow` takes `values` keyed by field id.
- The **New table row** trigger reads up to 500 rows in the table's order; for a larger table choose a view sorted newest first.

Crewhall's own alert channel (incoming webhooks) is separate; see [Crewhall Alert Channel Configuration](06-configuration.md#crewhall-alert-channel-configuration).

## Databases

Two connectors write to a database from a workflow step:

- **Supabase.** The connection's base URL is the project URL (`https://<ref>.supabase.co`) and its secret is a secret key (`sb_secret_…`) or the legacy `service_role` key. These keys pass row level security, so give the connection only to the projects that need it. `updateRows` and `deleteRows` need a `filter` in PostgREST form inside parentheses, for example `(id.eq.5)` or `(status.eq.open,created_at.lt.2026-01-01)`, so a step cannot change every row by mistake. `upsertRows` updates rows that share the key in `onConflict` (the primary key when it is empty). `callFunction` runs a Postgres function through `/rpc`.
- **Cloud Firestore.** Set the project id; the database id defaults to `(default)`. Sign in with a Google account that can write to the project, or use a refresh token with the `datastore` scope. Fields go in Firestore's typed form, for example `{"name": {"stringValue": "Ada"}, "age": {"integerValue": "36"}}`. `setDocument` creates the document or replaces all of its fields. The actions work on top-level collections.

PostgreSQL, SQL Server and MySQL have their own step: **Database** in the add-step panel runs a query through the [SQL Worker](15-sql-worker.md), on a connection from the worker's settings or on a connection string kept in a project secret (see [Workflows](20-workflows.md#database-steps)).

## Shopify

The connection's base URL is the address of the store, `https://<store>.myshopify.com`. Use the Admin API access token of an app installed on the store, with the scopes of the actions you use: `read_orders` for `listOrders` and `newOrders`, `write_customers` for `createCustomer`, and the write scope of the tagged resource for `addTags`. Shopify ends tokens of the client credentials grant after 24 hours, so a connection with such a token needs a new one every day.

`graphql` sends any other query or mutation. Shopify reports a rejected value in `userErrors` with status 200: `createCustomer` and `addTags` fail the job then, after `graphql` check `userErrors` in the next step.

## Microsoft

Outlook and OneDrive use Microsoft Graph. For **Sign in with Microsoft**, register an app in Microsoft Entra with the redirect address the connection form shows, and give it the delegated permissions `Mail.Send` and `Mail.Read` (Outlook), `Files.ReadWrite` (OneDrive), `User.Read` and `offline_access`. `writeTextFile` writes text only.

## Azure DevOps

Put the organization (the name after `dev.azure.com/`) in the connection and use a personal access token with the **Work Items (read and write)** scope, plus **Build (read and execute)** for `runPipeline`. For a server of your own, change the base URL and put the collection in the organization. `createWorkItem` and `updateWorkItem` send only the fields you fill in. `queryWorkItems` and the `newWorkItems` trigger give ids; read the rest of an item with `getWorkItem`.

## Google Drive and YouTube

For **Sign in with Google**, turn on the Google Drive API and the YouTube Data API v3 in the project of your OAuth client. Drive asks for the `drive` scope, which Google treats as restricted; YouTube asks for `youtube.force-ssl`. A connection that only reads public YouTube data can use an API key instead; `replyToComment` cannot.

`writeTextFile` replaces the content of a file that exists: make it with `createFile` and pass its `id`. To watch all videos of a channel, give `newVideos` the channel id with `UU` in place of the first `UC`.

## Google Sheets

Sheets needs an OAuth client. Put its id in the connection, and the client secret and a refresh token with the `spreadsheets` scope in secrets. The HTTP worker fetches an access token for every request. Gmail and Google Calendar offer the same refresh-token scheme; their sign-in scheme keeps the refresh token away from the worker (see [Sign-in Connections](#sign-in-connections-oauth)).
