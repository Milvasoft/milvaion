---
id: quick-start
title: Quick Start
sidebar_position: 2
description: Get Fulow up and running in minutes.
---

# Quick Start

Get Fulow running and your first workflow finished in a few minutes. You need Docker with Docker Compose, and a browser.

## Step 1: Start it

One file starts PostgreSQL, Redis, RabbitMQ, file storage, the API and six ready-made workers. All images are prebuilt.

```bash
curl -O https://raw.githubusercontent.com/Milvasoft/fulow/master/deploy/compose/all-in-one.yml
docker compose -f all-in-one.yml up -d
```

The first start downloads the images. After that it takes under a minute and uses about 1 GB of memory. Check it with:

```bash
docker compose -f all-in-one.yml ps
```

Port 5000 is taken? Start it with `FULOW_PORT=5055 docker compose -f all-in-one.yml up -d`. For a smaller setup without Redis and RabbitMQ, see [Deployment](07-deployment.md).

## Step 2: Sign in

Nothing has a default password. The API writes a one-time setup token to its log:

```bash
docker compose -f all-in-one.yml logs api | grep "setup token"
```

On Windows PowerShell, use `Select-String "setup token"` instead of `grep`.

Open **http://localhost:5000**, enter the token and choose a password for `rootuser`.

## Step 3: Run a workflow

1. Open **Workflows** and click **Start from a template**.
2. On **Two calls at the same time**, click **Use template**. It opens in the builder.
3. Click **Test**. The two calls run side by side on the HTTP worker, and the last step puts the answers together.

Click a step to see its input, output and logs. The other templates need an account first, such as Slack or an AI key; the card says which.

A template is created paused. Turn the workflow on in its **Settings** when its schedule or triggers should start it.

## Step 4: Schedule a job

A job is one piece of work with a schedule. In **Jobs**, click **Create Job**, pick the HTTP worker and its `HttpRequestSenderJob`, enter an address and the schedule `0 * * * * *` (every minute, seconds first), and save.

The same over the API, with a key from **Settings → API keys** (see [API Keys](24-api-keys.md)):

```bash
curl -X POST http://localhost:5000/api/v1/jobs/job \
  -H "X-ApiKey: $FULOW_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "displayName": "My first job",
    "workerId": "http-worker-01",
    "selectedJobName": "HttpRequestSenderJob",
    "cronExpression": "0 * * * * *",
    "isActive": true,
    "jobData": "{\"url\": \"https://example.com\", \"method\": \"GET\"}"
  }'
```

The answer holds the job's id in `data`. Open the job to see its runs and their logs as they happen. To start it by hand:

```bash
curl -X POST http://localhost:5000/api/v1/jobs/job/trigger \
  -H "X-ApiKey: $FULOW_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{ "jobId": "YOUR_JOB_ID", "reason": "Manual test" }'
```

## Stop it

```bash
docker compose -f all-in-one.yml down       # keeps the data
docker compose -f all-in-one.yml down -v    # deletes the data too
```

## When something does not work

| What you see | What to check |
|---|---|
| The dashboard does not open | `docker compose -f all-in-one.yml logs api`. On the first start the API waits for PostgreSQL and creates the tables. |
| A job stays queued | Its worker is not online: look at **Workers**. |
| A step asks for a connection | The template needs an account. Add it under **Settings → Connectors** and pick it in the step. |

## Next

- [Workflows](20-workflows.md): every step type, expressions and triggers
- [Core concepts](03-core-concepts.md): jobs, occurrences and workers
- [Your first worker](04-your-first-worker.md): run your own code
- [Deployment](07-deployment.md): production setups
