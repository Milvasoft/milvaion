# Cloud Jobs Worker

Built-in worker that starts work on cloud services and waits for it, like Kestra's `aws.lambda.Invoke`,
`aws.glue.StartJobRun`, `aws.athena.Query`, `aws.ecs` RunTask, `databricks.job.*`, Cloud Run jobs, Azure Container Apps
jobs and Azure Functions.

## Jobs

| Job | Does | Waits |
| --- | --- | --- |
| `AwsLambdaInvokeJob` | Invokes a function (RequestResponse, Event or DryRun) and returns its response | the call itself |
| `AwsGlueStartJobRunJob` | `StartJobRun` with arguments and worker overrides | until SUCCEEDED / FAILED / TIMEOUT / STOPPED |
| `AwsAthenaQueryJob` | `StartQueryExecution`, then returns up to `MaxRows` rows as objects | until SUCCEEDED / FAILED / CANCELLED |
| `AwsEcsRunTaskJob` | `RunTask` (Fargate/EC2, awsvpc networking, container overrides) | until STOPPED; fails on a non-zero exit code |
| `DatabricksRunJob` | Jobs API 2.1 `run-now` with job/notebook parameters | until TERMINATED / SKIPPED / INTERNAL_ERROR |
| `GcpCloudRunJobExecuteJob` | Runs a Cloud Run job with args, env, task count and timeout overrides | until the execution completes |
| `AzureContainerAppsJobStartJob` | `Microsoft.App/jobs/{job}/start` with an optional template override | until Succeeded / Failed / Stopped |
| `AzureFunctionInvokeJob` | HTTP call with `x-functions-key`; 4xx fails at once, 5xx/429 are retried | the call itself |

### Waiting

The waiting jobs share one loop: start, read the status every `PollIntervalSeconds` (default: the worker's
`DefaultPollIntervalSeconds`, never below `MinPollIntervalSeconds`), log each change of state (and the unchanged state
every 5 minutes) to the occurrence log, and stop when the run ends:

- success returns the result;
- a failed, cancelled or timed-out remote run fails the job without retries (a retry would start a second run);
- after `TimeoutMinutes` (capped by the worker's `MaxWaitMinutes`) the job fails and, with `CancelOnTimeout`, asks the
  run to stop (Glue `BatchStopJobRun`, Athena `StopQueryExecution`, ECS `StopTask`, Databricks `runs/cancel`, Cloud Run
  `CancelExecution`, Container Apps `executions/{name}/stop`);
- cancelling the occurrence also asks the run to stop;
- up to 5 status reads in a row may fail (network, throttling) before the job gives up and is retried.

`Wait: false` returns as soon as the run started, with its id in `RunId`.

Athena (`ClientRequestToken`), ECS (`ClientToken`) and Databricks (`idempotency_token`) get the occurrence id as their
idempotency token, so a retried occurrence attaches to the run it already started.

### Result

```json
{ "Provider": "Aws", "Operation": "GlueStartJobRun", "RunId": "jr_...", "State": "SUCCEEDED", "Waited": true,
  "Succeeded": true, "DurationMs": 183000, "Output": null, "OutputTruncated": false,
  "Details": { "executionTimeSeconds": 170, "dpuSeconds": 340.0 } }
```

`Output` holds the Lambda or function response (parsed when JSON) or the Athena rows; it is cut at the worker's
`MaxResultBytes` / `MaxAthenaRows` and `OutputTruncated` says so.

## Connections and secrets

Connections are configured under `CloudJobsWorker` and picked with `ConnectionName`. A job may fill or override
connection fields in `Connection`, using project secret references that the API resolves at dispatch:

```json
{ "ConnectionName": "Prod", "Connection": { "Token": "{{secret:databricks-token}}" }, "JobId": 123 }
```

`AllowInlineConnections: false` restricts jobs to configured connections (and refuses function URLs in job data).

```json
"CloudJobsWorker": {
  "AllowInlineConnections": true,
  "DefaultPollIntervalSeconds": 15,
  "MinPollIntervalSeconds": 2,
  "MaxWaitMinutes": 1440,
  "MaxResultBytes": 1048576,
  "MaxAthenaRows": 10000,
  "Aws":            { "Prod": { "Region": "eu-west-1" } },
  "Gcp":            { "Prod": { "ProjectId": "my-project", "Region": "europe-west1", "CredentialsJson": "" } },
  "Azure":          { "Prod": { "SubscriptionId": "...", "TenantId": "...", "ClientId": "...", "ClientSecret": "..." } },
  "Databricks":     { "Prod": { "Host": "https://adb-123.4.azuredatabricks.net", "Token": "..." } },
  "AzureFunctions": { "Orders": { "BaseUrl": "https://orders.azurewebsites.net", "FunctionKey": "..." } }
}
```

AWS without keys uses the default credential chain (task/instance role); Google Cloud without a key uses application
default credentials; Azure without a client secret uses `DefaultAzureCredential` (managed identity with `ClientId`).

Keep `MaxWaitMinutes` below the job consumers' `ExecutionTimeoutSeconds` in `JobConsumers`, so the worker stops the
remote run itself before the SDK's execution timeout ends the occurrence.

## Running

```bash
docker build -f src/Workers/CloudJobsWorker/Dockerfile -t milvaion-cloud-jobs-worker .
docker run -d --name cloud-jobs-worker --network milvaion_milvaion-network milvaion-cloud-jobs-worker

cd src/Workers/CloudJobsWorker && dotnet run
```
