# App integrations

Goal: workflows that people who are not developers can build, the way n8n works. They pick an app card such as Gmail, WhatsApp or Instagram, sign in to the service, and pick an action or a trigger. The motivating case is "reply automatically to the comments on one Instagram post".

Everything here is built on [connectors](connectors.md): an app is a connector definition (JSON data, never code), and an action runs as a job of the HTTP worker. The work has three phases. Each phase can ship on its own.

## Phase 1: app cards (built-in connectors and the Apps palette)

**New built-in connectors**, JSON files in `src/Milvaion.Application/Connectors/BuiltIn/`:

| Key | Actions | Auth |
|---|---|---|
| `gmail` | `sendMessage`, `listMessages` | Bearer access token, or OAuth refresh token as in Google Sheets |
| `google-calendar` | `listEvents`, `createEvent` | Same as Gmail |
| `whatsapp` | `sendText`, `sendTemplate` (WhatsApp Cloud API) | Bearer system-user token. Settings: phone number id, Graph version |
| `instagram` | `listMedia`, `listComments`, `replyToComment` (Graph API) | Bearer page or user token. Setting: Graph version |
| `discord` | `sendMessage` | The webhook address is the secret, as for Google Chat |
| `notion` | `createPage` | Bearer integration token. Setting: `Notion-Version` |
| `stripe` | `listCharges`, `createCustomer` | Bearer secret key. Form bodies |

Gmail's `sendMessage` takes `raw`, an RFC 2822 message in base64, because the Gmail API only accepts messages in that form. A workflow builds it with the `base64()` expression function. Google accepts standard base64 as well as base64url for byte fields. A connector template cannot encode values, so a friendlier `to`/`subject`/`text` form waits for a body helper (open question 1).

**Builder**: the node palette gets an "Apps" section that lists every connector of the catalog (`GET /connectors`, built-in and imported) as a card with its logo (`ServiceLogo`, simple-icons, CC0; a Material symbol for brands that are not in simple-icons). Picking one adds an inline Task step on the HTTP worker (`HttpRequestSenderJob`) whose job data is `{ connector: { connection: "", action, version }, input }`, with the first action and its required inputs filled in. A connector section in the step panel lets the user pick a connection of that connector (or create one on the Connectors page) and an action. Changing the action resets the input to that action's required fields.

No API change. No migration.

## Phase 2: "Sign in with Google / Meta" (`oauth2` connections)

Before this phase, a connection that used OAuth needed a refresh token pasted into a project secret, and the HTTP worker exchanged it for an access token on every run, so the worker held the refresh token. A connection can now sign in instead.

**Auth type `oauth2`** (authorization code with PKCE) in a connector's auth list:

```json
{ "key": "signIn", "label": "Sign in with Google", "type": "oauth2", "provider": "google",
  "scopes": ["https://www.googleapis.com/auth/gmail.send", "openid", "email"],
  "authorizeParams": { "access_type": "offline", "prompt": "consent" },
  "secrets": [{ "name": "refreshToken", "required": false }] }
```

The definition names the provider, the scopes and extra authorize parameters only. **The authorize, token and user-info addresses come from the server's configuration, never from the definition**, so an imported connector cannot send the client secret or a code to an address of its own. The one secret slot names where the sign-in keeps its token; nobody types it.

Built-in schemes: `gmail` and `google-calendar` (provider `google`), `instagram` and `whatsapp` (provider `meta`). The token and API-key schemes stay next to them.

**OAuth clients** are per install, in `MilvaionConfig:Connectors:OAuth`:

```json
"Connectors": { "OAuth": {
  "CallbackBaseUrl": "https://milvaion.example.com",
  "StateMinutes": 10,
  "Providers": {
    "google": { "ClientId": "...", "ClientSecret": "..." },
    "meta":   { "ClientId": "...", "ClientSecret": "..." } } } }
```

`google` and `meta` know their addresses (`AuthorizeUrl`, `TokenUrl`, `UserInfoUrl`, `AccountProperty` can still be set). Without `CallbackBaseUrl` the callback is built from the request's scheme, host and path base. The redirect URI to register with the provider is `<CallbackBaseUrl>/api/v1/connectors/oauth/callback`; the Connectors page shows it. A provider without a client id is not offered. Milvaion Cloud can ship its own verified clients later; self-hosted installs never depend on ours.

**Flow**

1. The user saves the connection with the sign-in scheme; the page then starts the sign-in (or the user presses the sign-in button on the row). `POST /connectors/connection/oauth/start` takes the connection id, the scheme and the page to come back to, and returns the authorize URL. The `state` is random, kept in the key-value store for `StateMinutes` with the project, connection, scheme, PKCE verifier, redirect URI and return page, and used once.
2. The provider redirects to `GET /api/v1/connectors/oauth/callback?code&state` (anonymous; the state is the proof). The API exchanges the code (with the PKCE verifier and the client secret), and for Meta exchanges the short-lived token for a long-lived one. It stores the refresh token (Meta: the long-lived token) as a project secret named `connector-<connection>-oauth`, encrypted like every secret, points the connection's slot at it, reads the account (`email` for Google, `name` for Meta) into `AccountName`, and redirects back to the page with `?oauth=connected` or `?oauth=failed&message=…`.
3. At dispatch, where the request is built, the API gets an access token: from the key-value store, encrypted, cached until a minute before it expires (at most 12 hours), or else by refreshing (Meta: by exchanging the stored token again) under a short lock so concurrent dispatches refresh once. A rotated token is written back to the secret. **The worker's message carries only `Authorization: Bearer <access token>`; the HTTP worker never sees the refresh token or the client secret.**
4. If the refresh fails with `invalid_grant` (Meta: error code 190), the dispatch fails with "sign in again" and the connection's `SignInError` is set; the Connectors page shows it, and a new sign-in clears it.

Migration `AddConnectorOAuth` adds `AccountName` and `SignInError` to `ConnectorConnections`.

**Google review.** Gmail scopes that read mail (`gmail.readonly`, `gmail.modify`) are *restricted* scopes. An app that is published to users outside its own Workspace needs Google's verification and a yearly third-party security assessment (CASA). `gmail.send` is *sensitive*: it needs verification but no assessment. Without verification, an app in "Testing" mode allows up to 100 test users, and their refresh tokens expire after 7 days. For self-hosted installs inside one Workspace organisation, an "Internal" app needs no review. Calendar and Sheets scopes are sensitive. Meta needs App Review for `instagram_manage_comments`, `pages_read_engagement` and `whatsapp_business_messaging` before accounts other than the app's own roles can use it.

**Permissions**: starting a sign-in needs `ConnectorManagement.Update` and the right to choose where secrets are written, as creating a connection does.

## Phase 3: app triggers

### Polling app triggers

Triggers such as "new Gmail message", "new Instagram comment" or "new Stripe charge". They build on the event trigger store (`EventTriggerStore`, `EventTriggerChecker`): a lease per trigger, `NextCheckAt`, a `Watermark`, and the firing table that already dedupes events.

- A connector definition has a `triggers` list next to `actions`. A trigger names a list action, input merged over the user's input, the path of its items (`messages`, `data`) and the item's id path (default `id`). Built in: `gmail.newMessages`, `instagram.newComments`, `instagram.newMedia`, `stripe.newCharges`.
- The polling source `connector` (next to `http` and `job`) takes `{ connection, trigger | action + itemsPath + idPath, input, timeoutSeconds }`. **It runs in the API, not through the HTTP worker**: polling must answer within the check, and the worker has no way to give an answer back to the checker. The request is built by the same connector request builder, secrets are resolved value by value, and it goes through the guarded event-trigger HTTP client (no private addresses, no redirects, a response size cap), as HTTP polling does. Sign-in connections get their access token as at dispatch; client-credentials and refresh-token schemes are refused for polling.
- Dedupe: each item's id goes into the firing table of the trigger. The first check only records the ids that are there and sets the watermark to `seeded`, so old items do not flood the workflow. Later checks start one run per id not seen before, oldest first (lists come newest first), at most 50 per check; the rest are picked up by the next check. Changing the settings of a connector trigger seeds again.
- A non-2xx answer fails the check with the service's own error message (`error.message`, `error_description`, …).
- The Instagram example: a trigger "new comment" (`listComments(mediaId)`), then an Agent or Transform step that writes the answer, then `instagram.replyToComment(commentId)`. Skipping the account's own comments is up to the workflow for now (a condition on `input.item.from.id`).

### Service-preset webhook triggers

A webhook trigger takes a preset in its `config`:

```json
{ "preset": "meta", "verifyTokenSecret": "meta-verify", "events": ["comments", "messages"] }
```

The trigger's `secretName` is the signing secret (the Meta app secret, Stripe's `whsec_…`, GitHub's webhook secret) and is required with a preset. `events` filters by event name (`*` and `prefix.*` work); empty takes every event.

| Preset | What Milvaion does |
|---|---|
| `meta` (WhatsApp, Instagram, Messenger) | Answers `GET /hooks/<token>?hub.mode=subscribe&hub.verify_token=…&hub.challenge=…` itself: if the verify token equals the secret `verifyTokenSecret` names, it returns the challenge as plain text, else 403. Checks `X-Hub-Signature-256` (HMAC-SHA256 of the body with the app secret) on POST. Splits `entry[].changes[]` (or `entry[].messaging[]`) into one run each; the event name is the change's `field`. |
| `stripe` | Checks `Stripe-Signature` (`t=…,v1=…`, any `v1` may match, 5 minute tolerance). One run per event; the name is `type`, the dedupe key the event id. |
| `github` | Checks `X-Hub-Signature-256`, answers `ping` without a run. The name is `X-GitHub-Event`, the dedupe key `X-GitHub-Delivery`. |

A preset webhook always acknowledges at once with `{ runs, ignored, duplicates }` (services retry on slow answers), so it has no response wait. An event that was already received (same key) starts nothing, so a service's retries do not run a workflow twice.

## Open questions

1. Gmail send: add a small, safe body helper (for example a `mime` body type that builds the message from `to`, `subject`, `text` and refuses line breaks in header fields), or keep `raw` with `base64()`?
2. Phase 2 uses one OAuth client per install (configuration). Is a per-project client (settings page, more flexible for agencies) needed later?
3. Phase 2: should Milvaion Cloud go through Google verification and the CASA assessment for Gmail read scopes, or offer only `gmail.send` at first?
4. Should apps also show up as trigger cards in the same palette section ("When a new comment arrives"), or stay on the triggers panel?
