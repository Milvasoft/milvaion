---
id: browser-workflows
title: "Browser Steps in Workflows"
sidebar_label: "Browser Steps in Workflows"
sidebar_position: 142
description: "Start a headless browser in a container from a workflow, scrape pages through it with WebScrapeJob, send the result on and remove the browser."
keywords: [milvaion browser, headless chrome, service container, web scraping workflow, webscrapejob, browser endpoint]
---
# Browser Steps in Workflows

A workflow can start its own headless browser, scrape pages through it and remove it again:

1. **Container Worker** `StartServiceContainerJob` starts a container that keeps running (for example `chromedp/headless-shell`), waits until its port answers and returns its address.
2. **HTTP Worker** `WebScrapeJob` loads the pages in that browser: its `browserEndpoint` is the address of the first step.
3. Any step uses the result, for example a Google Chat message through a [connector](/docs/milvaion/2.0/connectors).
4. `StopServiceContainerJob` removes the browser. If no step removes it, the Container Worker does once its lifetime ends.

An HTTP Worker that has a browser of its own (`HttpWorker:Browser:Endpoint`) does not need the first and last steps. A browser per workflow is useful when only some workflows need one, when a run should not share a browser with others, or when the browser needs its own settings.

## Start a Service Container

`StartServiceContainerJob` runs on the Container Worker with Docker enabled. Its job data:

```json
{
  "image": "chromedp/headless-shell:latest",
  "port": 9222,
  "memoryLimit": "1g",
  "lifetimeSeconds": 600
}
```

| Field | Default | Description |
|---|---|---|
| `image` | required | Image; the worker's `AllowedImagePrefixes` apply. |
| `port` | required | Port the service listens on in the container (9222 for headless Chrome). |
| `entrypoint`, `command`, `environment`, `inputFiles`, `user` | image's | As in `RunContainerJob`. |
| `pullPolicy`, `registryCredentials` | `IfNotPresent` | As in `RunContainerJob`. |
| `network` | worker default | Docker network to join; must be allowed by the worker. |
| `cpuLimit`, `memoryLimit` | worker default | e.g. `1`, `1g`. |
| `readyCheck` | `Tcp` | `Tcp` waits until the port accepts connections; `None` is done as soon as the container runs. |
| `readyTimeoutSeconds` | `60` | Seconds to wait for the port (1 to 600). If it does not answer, the job fails with the container's last output and the container is removed. |
| `lifetimeSeconds` | worker default (900) | Seconds before the worker removes the container even if no stop step runs; at most the worker's maximum (3600). |

Result:

| Field | Description |
|---|---|
| `endpoint` | Address for other workers, e.g. `http://172.17.0.5:9222`. |
| `host`, `port` | Parts of `endpoint`. |
| `containerId`, `containerName` | For `StopServiceContainerJob`. |
| `image`, `expiresAt` | The image and when the worker removes the container. |

**Where the address points.** By default nothing is published on the Docker host: `endpoint` is the container's address on its Docker network, so the HTTP Worker must be on that network too (or on the Docker host). When the HTTP Worker runs elsewhere, set `ContainerWorker:Docker:Services:AdvertisedHost` to an address of the Docker host that it reaches. The port is then published on `PublishAddress` with a port Docker picks, and `endpoint` is `http://<AdvertisedHost>:<that port>`.

## Scrape Through It

`WebScrapeJob` takes the address in `browserEndpoint`:

```json
{
  "url": "https://milvasoft.com",
  "render": "Browser",
  "browserEndpoint": "{{ steps.browser.result.endpoint }}",
  "fields": { "title": "h1" },
  "includeText": true
}
```

The HTTP Worker connects only to browsers its configuration allows, since it does so from inside its network. List them in `HttpWorker:Browser:AllowedEndpoints`:

| Entry | Allows |
|---|---|
| `172.17.0.0/16` | Any address in the range: use the subnet of the Docker network the browsers start on. |
| `10.0.0.12:9222` | One host and port. |
| `10.0.0.12` or `chrome` | A host on any port. |
| `*` | Any address. |

Empty (the default) refuses every `browserEndpoint`. A refused address fails the step with the reason, and nothing is loaded. The HTTP Worker's [security settings](/docs/milvaion/2.0/http-worker#worker-security-settings) still apply to every page and request the browser loads.

## Stop It

```json
{ "containerId": "{{ steps.browser.result.containerId }}" }
```

`StopServiceContainerJob` removes only containers that `StartServiceContainerJob` started (it checks their label), so job data cannot remove other containers of the Docker host. A container that is already gone counts as success with `removed: false`.

Connect the scrape step's `error` port to the stop step too, so the browser is removed when the scrape fails. If the stop step never runs, for example when the run is cancelled, the Container Worker removes the container when `expiresAt` passes. It checks every `ReaperIntervalSeconds` and finds the containers by their labels, so this works after a restart of the worker as well.

## Example: Scrape a Page and Post It to Google Chat

| Step (key) | Job | Input |
|---|---|---|
| `browser` | `StartServiceContainerJob` | `{ "image": "chromedp/headless-shell:latest", "port": 9222, "lifetimeSeconds": 600 }` |
| `scrape` | `WebScrapeJob` | `{ "url": "https://milvasoft.com", "render": "Browser", "browserEndpoint": "{{ steps.browser.result.endpoint }}", "fields": { "title": "h1" }, "includeText": true }` |
| `notify` | `HttpRequestSenderJob`, Google Chat connector `sendMessage` | `{ "text": "{{ steps.scrape.result.fields.title }}" }` |
| `stop` | `StopServiceContainerJob` | `{ "containerId": "{{ steps.browser.result.containerId }}" }` |

Edges: `browser → scrape → notify → stop`, and `scrape (error) → stop`.

## Worker Settings

Container Worker (`ContainerWorker:Docker:Services`):

| Setting | Default | Description |
|---|---|---|
| `Enabled` | `true` | Whether `StartServiceContainerJob` runs (Docker must be enabled). |
| `AdvertisedHost` | empty | Address of the Docker host other workers reach. Empty: nothing is published. |
| `PublishAddress` | `127.0.0.1` | Host address published ports bind to. A DevTools endpoint has no password: bind it to an address only the workers reach. |
| `DefaultLifetimeSeconds` | `900` | Lifetime when job data sets none. |
| `MaxLifetimeSeconds` | `3600` | Most job data may ask for. |
| `MaxRunning` | `10` | Most service containers running at once on the Docker host; a start beyond it fails and is retried. |
| `ReaperIntervalSeconds` | `30` | Seconds between checks for expired containers. |

The worker's other Docker rules (allowed images and networks, CPU and memory limits, no-new-privileges) apply to service containers as to `RunContainerJob`.

HTTP Worker (`HttpWorker:Browser`):

| Setting | Default | Description |
|---|---|---|
| `Endpoint` | empty | The worker's own browser, used when a job names none. |
| `AllowedEndpoints` | empty | Browsers job data may name in `browserEndpoint`. |
| `MaxConcurrentPages` | `4` | Pages open at once on this worker, across all browsers. |
