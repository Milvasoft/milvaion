# Storage Worker

Built-in worker for object storage: Amazon S3 and S3-compatible servers (MinIO, SeaweedFS, Cloudflare R2, Wasabi, GCS
interoperability), Azure Blob Storage and Google Cloud Storage. It covers what Kestra's `aws.s3.*`, `gcp.gcs.*`,
`azure.storage.blob.*` and `minio.*` tasks do. Every job returns a typed JSON result so workflow steps can map its fields.

## Jobs

| Job | What it does |
|-----|--------------|
| `StorageListJob` | Lists objects under a prefix, with an optional glob (`**/*.csv`), recursive or one level, capped |
| `StorageUploadJob` | Uploads inline content, the content of a URL, or a file of the working directory |
| `StorageDownloadJob` | Downloads an object into the working directory and/or returns it inline when small |
| `StorageCopyJob` | Copies one object or a prefix, server-side within a connection, through a temp file across connections/providers |
| `StorageMoveJob` | Copy, then deletes the sources once every copy succeeded |
| `StorageDeleteJob` | Deletes one key, or a prefix with `ConfirmDelete`, a limit and an optional dry run |
| `StoragePresignJob` | Generates a presigned GET or PUT URL |

### Common fields

- `Connection` (required): alias from `StorageWorker:Connections`, offered as a dropdown in the job form.
- `Bucket`: bucket (S3/GCS) or container (Azure). Empty uses the connection's `DefaultBucket`.
- `Credentials`: optional credentials replacing the connection's for this job. Use project secret references, never literal
  values: `{ "AccessKey": "{{secret:s3-access-key}}", "SecretKey": "{{secret:s3-secret-key}}" }`. The endpoint always comes
  from the worker configuration. A connection can refuse job credentials with `AllowJobCredentials: false`.

### Examples

List CSV files:

```json
{ "Connection": "Minio", "Bucket": "exports", "Prefix": "2026/12/", "Glob": "**/*.csv", "MaxResults": 500 }
```

Upload the response of an API:

```json
{
  "Connection": "Minio", "Key": "raw/orders.json", "Source": "Url",
  "Url": "https://api.example.com/orders", "UrlHeaders": { "Authorization": "Bearer {{secret:orders-api-token}}" }
}
```

Copy a prefix from MinIO to Azure:

```json
{
  "Source": { "Connection": "Minio", "Bucket": "exports", "Prefix": "2026/12/" },
  "Destination": { "Connection": "AzureArchive", "Bucket": "archive", "Prefix": "minio/2026/12/" },
  "Glob": "*.parquet", "MaxObjects": 200
}
```

Delete temporary files older runs left behind (preview first with `DryRun`):

```json
{ "Connection": "Minio", "Prefix": "tmp/", "Glob": "*.part", "ConfirmDelete": true, "MaxObjects": 100 }
```

### Glob syntax

Matched against the part of the key after the prefix: `*` within one folder, `**` across folders (`**/` also matches no
folder), `?` one character, `{a,b}` alternatives, `[abc]` and `[!abc]` character classes.

## Safety

- Prefix deletes need `ConfirmDelete: true`; an empty prefix also needs `AllowEntireBucket: true`.
- Prefix delete, copy and move list first and fail **before touching anything** when more objects match than `MaxObjects`
  (capped by `MaxObjectsPerJob`).
- `ReadOnly` connections refuse uploads, deletes, moves, copies into them and presigned PUT URLs.
- `AllowedBuckets` limits the buckets of a connection.
- Local paths are relative to `WorkingDirectory`; absolute paths and `..` escapes are refused.
- URL sources are refused when they resolve to private, loopback or link-local addresses (cloud metadata) unless
  `UrlSource:BlockPrivateNetworks` is false; every connection is checked, redirects included. `UrlSource:AllowedHosts`
  narrows them further.
- Presigned URLs and URL sources are never logged.

## Configuration

```json
"StorageWorker": {
  "WorkingDirectory": "/data/storage",
  "MaxInlineContentBytes": 1048576,
  "MaxListResults": 10000,
  "MaxObjectsPerJob": 1000,
  "MaxPresignExpirySeconds": 604800,
  "UrlSource": { "Enabled": true, "AllowedHosts": [], "BlockPrivateNetworks": true, "MaxBytes": 1073741824, "TimeoutSeconds": 300 },
  "Connections": {
    "Minio": { "Provider": "S3", "Endpoint": "http://minio:9000", "ForcePathStyle": true, "AccessKey": "...", "SecretKey": "...", "DefaultBucket": "milvaion" },
    "Aws": { "Provider": "S3", "Region": "eu-central-1", "DefaultBucket": "my-bucket" },
    "R2": { "Provider": "S3", "Endpoint": "https://<account>.r2.cloudflarestorage.com", "Region": "auto", "AccessKey": "...", "SecretKey": "..." },
    "GcsInterop": { "Provider": "S3", "Endpoint": "https://storage.googleapis.com", "AccessKey": "<HMAC key>", "SecretKey": "<HMAC secret>" },
    "AzureArchive": { "Provider": "AzureBlob", "ConnectionString": "DefaultEndpointsProtocol=https;AccountName=...;AccountKey=...", "ReadOnly": false },
    "Gcs": { "Provider": "GoogleCloudStorage", "ServiceAccountFile": "/secrets/gcs.json", "DefaultBucket": "my-bucket" }
  }
}
```

| Connection key | Providers | Meaning |
|----------------|-----------|---------|
| `Provider` | all | `S3`, `AzureBlob` or `GoogleCloudStorage` |
| `Endpoint` | S3, GCS | Custom endpoint (MinIO, R2, emulator). Empty = AWS / Google |
| `Region` | S3 | Default `us-east-1` |
| `ForcePathStyle` | S3 | Path-style addressing, needed by most S3-compatible servers |
| `AccessKey`, `SecretKey`, `SessionToken` | S3 | Empty = default AWS credential chain (env, profile, instance role) |
| `ConnectionString` | Azure | Account connection string |
| `AccountUrl` + `AccountName`/`AccountKey` or `SasToken` | Azure | Alternative to a connection string. SAS connections cannot presign |
| `ServiceAccountJson` / `ServiceAccountFile` | GCS | Service account key. Empty = application default credentials (no presigning) |
| `DefaultBucket`, `AllowedBuckets` | all | Bucket defaults and allow-list |
| `ReadOnly` | all | Refuse writes and deletes |
| `AllowJobCredentials` | all | Let job data replace the credentials (default true) |

Configuration values can come from environment variables, e.g. `StorageWorker__Connections__Minio__SecretKey`.

## Running

### Docker

```bash
docker build -f src/Workers/StorageWorker/Dockerfile -t milvaion-storage-worker .
docker run -d --name storage-worker --network milvaion_milvaion-network \
  -v storage-work:/data/storage \
  -e StorageWorker__Connections__Minio__SecretKey=... \
  milvaion-storage-worker
```

### Development

```bash
cd src/Workers/StorageWorker
dotnet run
```
