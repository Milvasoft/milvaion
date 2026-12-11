# Connectors

Owner: identity stream. PLAN.md decision 3: hand-built connectors on top of the HTTP worker, then generation from OpenAPI.

## Model

A **connector** is a versioned set of actions. It is data, never code. The built-in ones are JSON files in the API; imported ones are rows (`Connectors`: project, key, version, definition).

| Part | Content |
|---|---|
| Connector | key, name, version, default base URL, settings, auth schemes, error rules, actions |
| Auth scheme | type (none, bearer, basic, API key, OAuth 2 client credentials or refresh token, OAuth 2 sign-in (`oauth2`, see [app integrations](app-integrations.md)), secret in the URL) and the secret slots it needs |
| Action | name, JSON Schema of the input and of the output, request template, retry |
| Error rule | status codes and/or a JSON path with a value, permanent or transient, path of the message |

A **connection** (`ConnectorConnections`, project scoped) is what a project configures: connector, base URL, auth scheme, settings, and for every secret slot the *name* of a project secret. No secret value is stored. Creating one, or changing anything that decides which secret goes where, also needs `SecretManagement.Update`, as for AI connections.

## How an action runs

No new worker. A connector job is a job of the HTTP worker (`HttpRequestSenderJob`) with this job data:

```json
{ "connector": { "connection": "team-slack", "action": "sendMessage", "version": 1 }, "input": { "channel": "#ops", "text": "Done" } }
```

At dispatch, where secrets are resolved and AI connections are expanded today, the API replaces it with a plain HTTP request in the worker's message:

1. Load the connection of the occurrence's own project and the action. Without `version` the newest is used.
2. Check the input against the schema.
3. Render the request template. Secret slots become `{{secret:db:name}}`.
4. Resolve the references, as for any job.

The stored job, the cache, the occurrence and the failed-occurrence record hold the short form. If any step fails nothing is published and the occurrence fails with the reason, as for a missing secret.

Jobs and workflow Task steps need nothing new. A step's `Input` is merged over the job data, so `{ "input": { "text": "{{ steps.build.result.url }}" } }` works. The result of the job is the JSON of the response.

Two additions to the HTTP worker, both optional in its job data: `errorRules`, and `resultFormat: Body`. An older worker ignores them: the request still works, but a body such as Slack's `"ok": false` is not recognised as an error.

## Templates

Placeholders are `${input.x}`, `${setting.x}` and `${secret.x}`. They are not workflow expressions, which were evaluated before.

- A string that is exactly one placeholder keeps the JSON type. An absent input drops the property. Otherwise the value is inserted as text.
- `${secret.x}` is accepted only in the path, the base URL and the auth scheme.

What input data cannot do:

| Attempt | Why it fails |
|---|---|
| Add or rename a header, query or body property | Names come from the definition only. Unknown input names are refused. |
| Put a line break into a header | Control and non-ASCII characters are refused in header values. |
| Change the host or climb out of the path | The base URL has no input placeholders; path values are percent-encoded, `.` and `..` are refused, and the scheme, host and port of the result are compared with the base URL. Redirects are not followed. |
| Bring in a secret reference | References in names or values of the input are refused, and so is any reference in the rendered request that the connection did not put there. |
| Replace the request | Only `connector` and `input` are read. A `url` or `headers` next to them is dropped. |

Requests are made by the HTTP worker, so `HttpWorker:Security` applies to them. The API contacts no target.

## Retry and errors

`retry` becomes the worker's own retry policy. Requests that are not safe to repeat are retried on 429 and 503 only, never after a timeout. When a workflow step has a policy, the engine owns the retries and the connector's are left out. A rule marked permanent ends the job; a transient one leaves it to the retries of the job.

## Import from OpenAPI 3

One action per operation. JSON or YAML documents, from an upload or from a URL. YAML anchors and aliases are refused outright, which rules out alias bombs; other tags than the standard ones too. A URL is fetched through the outbound address guard of the project notification channels: no private, loopback or link-local address, no redirects, no proxy.

Limits: 5 MB, 64 levels, 500 operations, 2 000 `$ref` resolutions and 20 000 schema nodes after inlining. A `$ref` must point into the document (`#/…`). A `$ref` that contains itself becomes an open schema. Header parameters that Milvaion or HTTP own (`Authorization`, `Host`, `Cookie`, …) are left out.

A second import under the same key adds a version. Existing jobs keep the version they name. The base URL is copied into each connection, so a new version cannot send secrets to another host.

## Built in

Slack, Teams, Telegram, Google Chat, Google Sheets, GitHub, Jira, a generic webhook, and the apps of [app integrations](app-integrations.md): Gmail, Google Calendar, WhatsApp, Instagram, Discord, Notion and Stripe. The workflow builder lists every connector as an app card. Logos come from simple-icons (CC0); brands that are not there, such as Slack and Microsoft, get a symbol.

## Permissions and API

`ConnectorManagement.List/Create/Update/Delete`, project scoped. Under `/connectors`: `GET` (catalog), `POST import`, `DELETE connector`, `PATCH connections`, `GET connections/settings`, `POST|PUT|DELETE connection`, `POST connection/test`. A test runs the action through the HTTP worker as a normal job occurrence and also needs `ScheduledJobManagement.Trigger`.
