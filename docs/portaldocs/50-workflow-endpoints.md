---
id: workflow-endpoints
title: "Workflow Endpoints"
sidebar_label: "Workflow Endpoints"
sidebar_position: 140
description: "Serve a workflow as an HTTP endpoint of your project, with its own method, path parameters, optional API key and a generated OpenAPI document. Build an API without writing a service."
keywords: [milvaion endpoint, workflow api, no-code api, http trigger, openapi, rest endpoint, webhook response]
---

# Workflow Endpoints

An **Endpoint** trigger serves a workflow at an address of its own, such as:

```text
GET https://<milvaion>/api/v1/endpoints/<project>/orders/42
```

The request becomes the run input, the run's result becomes the response. Together with HTTP, SQL, connector and knowledge steps this is enough to build a small API without writing and hosting a service.

How it differs from a webhook trigger:

| | Webhook | Endpoint |
|---|---|---|
| Address | Random token | Your own method and path, with parameters |
| Response | Accepted at once | Waits for the run and returns its result |
| Key | Signature or token in the URL | Optional API key from a project secret |
| Documentation | – | OpenAPI document of all endpoints of the project |

## Creating an Endpoint

Open the workflow → **Triggers** → **Add trigger** → **Endpoint**.

| Field | Meaning |
|---|---|
| Method | `GET`, `POST`, `PUT`, `PATCH` or `DELETE`. Default `POST`. |
| Path | For example `orders/{id}/items`. Up to 10 segments of letters, digits, `.`, `_`, `-`, or a `{parameter}`. The first segment must be fixed text. |
| Summary | One line shown in the OpenAPI document. |
| API key | Optional. A project [secret](./secret-references) whose value callers must send. Without it the endpoint is public. |
| Response field | Optional. The field of the result sent as the response body; empty sends the whole result. |
| Wait (seconds) | How long the request waits for the run, 1 to 60. Default 30. |
| Rate limit | Calls per minute. |

Two endpoints of a project cannot answer the same method and path shape: `GET orders/{id}` and `GET orders/{orderId}` clash. The editor shows the full address and a `curl` example to copy.

The project part of the address is the project's slug (`default` when projects are not used).

## Calling an Endpoint

```bash
curl -X POST "https://<milvaion>/api/v1/endpoints/default/support/ask" \
  -H "Authorization: Bearer $KEY" \
  -H "Content-Type: application/json" \
  -d '{"question": "How do I reset my password?"}'
```

The key may also be sent as `X-Api-Key: <key>`.

### The run input

The input is built from three places, later ones winning on the same name:

1. the JSON body (`POST`, `PUT`, `PATCH`; it must be a JSON object),
2. the query string,
3. the path parameters.

`GET /orders/42?expand=items` gives the input `{ "expand": "items", "id": "42" }`. The input is checked against the workflow's input schema before a run starts.

### Responses

| Status | When | Body |
|---|---|---|
| 200 | The run completed in time | The result, or its response field |
| 202 | The run is still going when the wait ends | The run id; also in the `X-Milvaion-Run` header |
| 400 | The body is not valid JSON or not a JSON object | Error |
| 401 | The key is missing or wrong | Error |
| 404 | No endpoint has this path | Error |
| 405 | The path exists, but not with this method | Error |
| 413 | The body is too large | Error |
| 415 | The body is not JSON | Error |
| 422 | The run could not start, for example the input does not match the input schema | The reason |
| 429 | The rate limit was reached | Error |
| 500 | The run failed or was cancelled | Error |

Once a run has started, the response carries its id in `X-Milvaion-Run`, so a call can be found in **Runs**.

### What the result is

The result is the output of the workflow's last steps. With one last step it is that step's output; with several, an object of their outputs by step key. Use **Response field** to send just one field, for example the `results` of a knowledge search or the `text` of an agent.

## OpenAPI

**Triggers → Download OpenAPI** saves an OpenAPI 3.0 document of all endpoints of the current project: paths, path and query parameters, the request body from each workflow's input schema, and the bearer key scheme. Import it into Postman, Insomnia, an API gateway or a client generator.

The document itself is at `GET /api/v1/endpoints/openapi.json` and needs a signed-in user or a project [API key](./api-keys).

## Speed

Steps that run inside Milvaion (inline tasks, transforms, conditions, files, knowledge and agent steps) hand work to each other at once, without waiting for a polling interval. A short workflow typically answers in well under a second, plus the time its own calls take. Steps that go to a worker through the message broker add the broker round trip.

## Security

- An endpoint without an API key can be called by anyone who knows the address. Use a key for anything that reads or changes data.
- Keys are compared in constant time.
- Each call is a normal run with its input stored, so do not send secrets in the input; use [secret references](./secret-references) in the workflow instead.

## Related Topics

- [Workflows](./workflows): input schema, steps, other triggers
- [Forms and Chat](./forms-and-chat): public pages for people instead of programs
- [Knowledge Bases](./knowledge-bases): a search endpoint over your documents
- [Api Keys](./api-keys)
