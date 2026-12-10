---
id: files
title: "Files for Jobs and Workflows"
sidebar_label: "Files"
sidebar_position: 137
description: "Store files that jobs and workflow steps write, pass them between steps with milvaion:// refs, and upload files for job data, on local disk, S3-compatible storage (AWS S3, SeaweedFS, MinIO, R2) or Azure Blob."
keywords: [milvaion files, file store, s3, seaweedfs, minio, r2, azure blob, presigned url, workflow files, job output files]
---

# Files for Jobs and Workflows

Jobs often produce or need files: a CSV export, a generated PDF, an image to process. Milvaion keeps these files in a
file store and refers to each by a ref:

```
milvaion://<project>/<scope>/<file id>/<name>
milvaion://default/runs/0193b6a1-7c2e-7d4f-9a1b-2c3d4e5f6a7b/report.csv
```

A ref is plain text, so it travels in job data, in job results and in workflow step outputs like any other value.
The scope is `occurrences` for a file a job wrote, `runs` for a file a step of a workflow run wrote, and `uploads` for a
file a user uploaded in the dashboard.

## Storage providers

Set `FileStore:Provider` on the API:

| Provider | Use it for | Notes |
|---|---|---|
| `Local` (default) | One API instance, development | Files go under `FileStore:Local:RootPath` (`data/files`, relative to the API). Not shared between replicas. |
| `S3` | AWS S3, SeaweedFS, MinIO, Cloudflare R2, other S3-compatible services | Set `ServiceUrl` for anything but AWS; path-style addressing is used then. |
| `AzureBlob` | Azure Storage | Connection string, or `ServiceUri` with a managed identity. |
| `None` | Turning files off | The endpoints answer that files are disabled. |

The Docker Compose files (`standalone.yml`, `all-in-one.yml`) run SeaweedFS next to the API and generate its keys on
the first start, like the other secrets. The Helm chart leaves files off (`Provider: None`), because a pod's disk is
neither shared nor kept; point it at S3 or Azure Blob.

## Configuration

| Key | Default | Meaning |
|---|---|---|
| `FileStore:Provider` | `Local` | `Local`, `S3`, `AzureBlob` or `None`. |
| `FileStore:KeyPrefix` | empty | Prefix of every object key, to share a bucket. |
| `FileStore:DirectAccess` | `true` | Browsers and workers up- and download straight from the storage service with presigned URLs. `false`: the API signs its own URLs and passes the bytes through. |
| `FileStore:SigningKey` | random | Key of the URLs the API signs itself, 32 characters or more. Set it when you run more than one API replica; a random key changes on every restart. |
| `FileStore:UrlExpiryMinutes` | `15` | How long an upload or download URL works. |
| `FileStore:MaxFileSizeMb` | `1024` | Largest file. |
| `FileStore:DefaultRetentionDays` | `30` | Days a file is kept when the job asks nothing else. |
| `FileStore:MaxRetentionDays` | `365` | Most a job may ask for. `0` from a job means this maximum. |
| `FileStore:PendingUploadHours` | `24` | Uploads that were started but never completed are removed after this. |
| `FileStore:CleanupIntervalMinutes` | `60` | How often expired files are removed. |
| `FileStore:Local:RootPath` | `data/files` | Folder of the Local provider. |
| `FileStore:S3:Bucket` | | Bucket name. |
| `FileStore:S3:Region` | `us-east-1` | Region (also the signing region of compatible services). |
| `FileStore:S3:ServiceUrl` | | Endpoint of a compatible service, for example `http://seaweedfs:8333`. Empty for AWS. |
| `FileStore:S3:PublicServiceUrl` | | Endpoint browsers and workers use for presigned URLs, when it differs from `ServiceUrl`. |
| `FileStore:S3:ForcePathStyle` | `true` with `ServiceUrl` | Path-style addressing. |
| `FileStore:S3:AccessKey`, `SecretKey` | | Keys. Empty: the AWS default credential chain. |
| `FileStore:S3:CreateBucket` | `false` | Create the bucket if it is missing. |
| `FileStore:AzureBlob:ConnectionString` | | Storage account connection string. |
| `FileStore:AzureBlob:ServiceUri` | | Blob endpoint, used with a managed identity instead of a connection string. |
| `FileStore:AzureBlob:Container` | `milvaion-files` | Container. |
| `FileStore:AzureBlob:CreateContainer` | `false` | Create the container if it is missing. |

Keep the access keys, the connection string and the signing key in secrets, not in `appsettings.json`.

The health endpoint reports a `FileStore` check: it reaches the bucket or container (the Local provider writes and deletes a probe file).

## Writing files from a job

Workers reach the file store through the API. Give the worker the API address and an API key with the
`WorkerGateway.Connect` permission:

```json
"Worker": {
  "Files": {
    "ApiBaseUrl": "https://milvaion.example.com",
    "ApiKey": "<api key>"
  }
}
```

A worker that already uses the HTTP or gRPC worker gateway needs nothing more: `Files` falls back to that address and
key. The key is sent only to the API, never to the storage service.

```csharp
public async Task<string> ExecuteAsync(IJobContext context)
{
    var csv = await BuildReportAsync(context.CancellationToken);

    // Upload returns the stored file; its Ref is what you pass on.
    var file = await context.Files.UploadAsync(csv, "report.csv", "text/csv",
        new FileUploadOptions { RetentionDays = 7 }, context.CancellationToken);

    return JsonSerializer.Serialize(new { report = file.Ref });
}
```

Other calls:

| Call | Does |
|---|---|
| `UploadFileAsync(path, name?, contentType?, options?)` | Uploads a file from disk. |
| `DownloadAsync(ref)` | Opens a file as a stream. |
| `DownloadToFileAsync(ref, path?)` | Saves a file to disk and returns the path (a temporary path when none is given). |
| `ResolveRefsAsync(text?, directory?)` | Downloads every file a text (by default the job data) refers to and returns ref → local path. |
| `GetDownloadUrlAsync(ref)` | A short-lived URL to hand to someone else. |
| `IsAvailable` | Whether files are configured for this worker. Without it the calls throw an exception that says what to set. |

A file a job writes is linked to its occurrence, and in a workflow also to the run and the step. It shows on the
occurrence page and the workflow run page, where it can be downloaded or deleted.

## Passing files between workflow steps

Return the ref in the job's result. The step's output is the job's result, so the next step reads it like any other
output value:

```json
{ "inputFile": "{{steps.export.output.report}}" }
```

The receiving job gets the ref in its data and calls `DownloadAsync` or `ResolveRefsAsync`.

## File fields in job data

Mark a job data property that holds a ref with `[FileInput]`:

```csharp
public class ImportData
{
    [FileInput(Accept = ".csv,text/csv", MaxSizeMb = 50)]
    public string SourceFile { get; set; }
}
```

The schema of the property gets an `x-milvaion-file` hint, and the job form in the dashboard shows a file picker for it.
The chosen file is uploaded (scope `uploads`) and its ref written into the job data. The field still accepts a typed
value, such as a step output expression.

## Retention

Every file has an expiry time: `DefaultRetentionDays` unless the job asked for another number of days, capped by
`MaxRetentionDays`. A background service in the API removes expired files and uploads that were never completed, every
`CleanupIntervalMinutes`. Deleting a project expires its files, so they go with the next cleanup. Moving jobs or
workflows to another project moves their files with them.

## API

| Method and path | Permission | Does |
|---|---|---|
| `GET /api/v1/files?occurrenceId=&workflowRunId=` | Job or workflow Detail | Files of an occurrence or run. |
| `GET /api/v1/files/file?fileId=` | Job or workflow Detail | One file. |
| `POST /api/v1/files/upload` | Job or workflow Create, Update or Trigger | Multipart upload (`file`, optional `occurrenceId`, `workflowRunId`, `retentionDays`). |
| `POST /api/v1/files/upload/url` | Job or workflow Create, Update or Trigger | Starts a direct upload: returns the file id, ref and a PUT URL. |
| `POST /api/v1/files/upload/complete` | Job or workflow Create, Update or Trigger | Completes a direct upload (size and checksum are read back). |
| `GET /api/v1/files/download/url?fileId=` or `?ref=` | Job or workflow Detail | Short-lived download URL. |
| `GET /api/v1/files/download?fileId=` or `?ref=` | Job or workflow Detail | Redirects to the file or streams it. |
| `DELETE /api/v1/files/file?fileId=` | Job or workflow Delete | Deletes the file and its content. |
| `GET`/`PUT /api/v1/files/blob?token=` | Signed token | The API's own signed URLs (Local provider, or `DirectAccess: false`). |
| `POST /api/v1/worker-files/upload-url`, `complete`, `download-url` | API key with `WorkerGateway.Connect` | What `context.Files` calls. |

Downloads are always sent as attachments, so a file is never rendered in the dashboard's origin.
