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

Today a connection that uses OAuth needs a refresh token pasted into a project secret, and the HTTP worker exchanges it for an access token on every run. That means the worker holds the refresh token.

**New auth type `oauth2`** (authorization code with PKCE) in a connector's auth list:

```json
{ "key": "oauth", "type": "oauth2", "provider": "google",
  "authorizeUrl": "https://accounts.google.com/o/oauth2/v2/auth", "tokenUrl": "https://oauth2.googleapis.com/token",
  "scopes": ["https://www.googleapis.com/auth/gmail.send"], "extraAuthorizeParams": { "access_type": "offline", "prompt": "consent" } }
```

**Flow**

1. In the connection form the user clicks "Sign in with Google". `POST /connectors/connection/oauth/start` takes the connection id and returns the authorize URL. The `state` is a random value with a short life, kept server side with the project, connection, user and PKCE verifier. It is single use.
2. The provider redirects to `GET /api/v1/connectors/oauth/callback?code&state`. The API checks the state, exchanges the code at the token URL, and stores the refresh token as a project secret named `connector-<connection>-refresh-token`. The connection's secret slot points at that secret, as for every other secret. It also stores the account the token belongs to (an e-mail or page name) in the connection so the UI can show "Connected as …".
3. At dispatch, where the request is built, the API exchanges the refresh token for an access token. It caches the access token in Redis, encrypted, keyed by connection, until a minute before it expires. The worker's message carries only `Authorization: Bearer <access token>`. **The HTTP worker never sees the refresh token or the client secret.** If the refresh fails with `invalid_grant`, the occurrence fails permanently with "Sign in again", and the connection is marked as needing sign-in.
4. Providers that rotate refresh tokens (Meta long-lived tokens, Microsoft) get the new token written back to the secret.

**OAuth clients.** Each install brings its own Google and Meta OAuth client. An `OAuthClients` section in the configuration (or a project-level "OAuth apps" settings page) holds the client id, plus the client secret as a secret reference, per provider. The redirect URI to register with the provider is `<public API URL>/api/v1/connectors/oauth/callback`, and the UI shows it. Milvaion Cloud can ship its own verified clients later. Self-hosted installs never depend on ours.

**Google review.** Gmail scopes that read mail (`gmail.readonly`, `gmail.modify`) are *restricted* scopes. An app that is published to users outside its own Workspace needs Google's verification and a yearly third-party security assessment (CASA). `gmail.send` is *sensitive*: it needs verification but no assessment. Without verification, an app in "Testing" mode allows up to 100 test users, and their refresh tokens expire after 7 days. For self-hosted installs inside one Workspace organisation, an "Internal" app needs no review. Calendar and Sheets scopes are sensitive. Meta needs App Review for `instagram_manage_comments`, `pages_read_engagement` and `whatsapp_business_messaging` before accounts other than the app's own roles can use it.

**Permissions**: starting a sign-in needs `ConnectorManagement.Update` and `SecretManagement.Update`, as creating a connection does today.

## Phase 3: app triggers

### Polling app triggers

These are triggers such as "new Gmail message", "new Instagram comment" or "new row in a Sheet". They build on the event trigger store (`EventTriggerStore`, `EventTriggerChecker`): a lease per trigger, `NextCheckAt`, a `Watermark`, and `RuntimeState`.

- A connector definition gets a `triggers` list next to `actions`. A trigger names a list action, the JSON path of its items (`$.messages`, `$.data`), the item's id path, and optionally a timestamp path for the watermark.
- A new polling source `connector` (next to `http` and `job`) runs the list action. It goes through the HTTP worker, so `HttpWorker:Security` and OAuth from phase 2 apply, and the API itself never contacts the service. The source compares the items with the watermark. It starts one run per new item, oldest first, with the item as the event, and moves the watermark forward.
- Dedupe: the watermark is the newest timestamp seen. `RuntimeState` keeps the ids seen at that timestamp, capped at 500, because several items can share one second. The first check after the trigger is created only sets the watermark, so old items do not flood the workflow.
- Limits: at least 60 seconds between checks (the current `MinIntervalSeconds`), at most 50 runs per check, and the rest wait for the next check.
- The Instagram example: a trigger "new comment on media X" whose list action is `listComments(mediaId)`, followed by an Agent or Transform step that writes the answer, followed by `instagram.replyToComment(commentId)`. A comment whose author is the account itself is skipped, so the workflow does not answer its own replies.

### Service-preset webhook triggers

Webhook triggers already exist. A preset adds what one service needs:

| Service | What Milvaion does |
|---|---|
| WhatsApp, Instagram, Messenger (Meta) | Answers `GET ?hub.mode=subscribe&hub.verify_token=…&hub.challenge=…` itself: if the verify token matches the trigger's secret, it returns the challenge as plain text. It checks `X-Hub-Signature-256` (HMAC-SHA256 of the body with the app secret) on POST. It splits `entry[].changes[]` into one event each. |
| Stripe | Checks `Stripe-Signature` (timestamp plus HMAC, 5 minute tolerance). Filters on `type`. |
| GitHub | Checks `X-Hub-Signature-256`. Filters on `X-GitHub-Event` and `action`. |

The verify token and the signing secret are project secrets that the trigger names. The preset sets the trigger's filter and the shape of its event, so the next step reads `{{ trigger.event.comment.text }}` and not raw envelopes. Meta expects an answer within a few seconds, so the webhook acknowledges before the run starts, as it does today.

## Open questions

1. Gmail send: add a small, safe body helper (for example a `mime` body type that builds the message from `to`, `subject`, `text` and refuses line breaks in header fields), or keep `raw` with `base64()`?
2. Phase 2: one OAuth client per install (configuration) or per project (settings page, more flexible for agencies)?
3. Phase 2: should Milvaion Cloud go through Google verification and the CASA assessment for Gmail read scopes, or offer only `gmail.send` at first?
4. Phase 3: are polling triggers enough for Instagram comments, or are Meta webhooks a must? Webhooks need a public HTTPS address and App Review. Polling at 60 seconds works for a single account without either.
5. Should apps also show up as trigger cards in the same palette section ("When a new comment arrives"), or stay on the triggers panel?
