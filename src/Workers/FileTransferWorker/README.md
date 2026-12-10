# File Transfer Worker

Built-in Milvaion worker for moving files between servers and preparing them on the way, the equivalent of Kestra's `fs.sftp.*`, `fs.ftp.*`, `fs.ftps.*`, `fs.smb.*`, `compress.*` and `crypto.openpgp.*` plugins.

- **Protocols:** SFTP ([SSH.NET](https://github.com/sshnet/SSH.NET)), FTP and FTPS explicit or implicit ([FluentFTP](https://github.com/robinrodricks/FluentFTP)), SMB 2/3 ([SMBLibrary](https://github.com/TalAloni/SMBLibrary)).
- **Archives:** zip, tar, tar.gz and gzip, both ways.
- **PGP:** encrypt, decrypt, sign and verify with [PgpCore](https://github.com/mattosaurus/PgpCore).

## Workspaces: how files move between steps

Milvaion has no shared file store for jobs, so this worker keeps files in a **workspace**: a folder under `WorkingDirectory` named after the job data's `workspaceId`.

- Steps that give the **same `workspaceId`** see the same files. In a workflow, give every step `"workspaceId": "{{ run.id }}"`.
- Without a `workspaceId` a job gets a workspace of its own execution (named after the occurrence id), which is only useful for one-step jobs such as `FileCopyJob`.
- Workspaces live at `{WorkingDirectory}/p{projectId}/{workspaceId}`, so two projects never see each other's files even with the same name. Ids that are not plain names (letters, digits, `.`, `_`, `-`) are hashed.
- Workspaces not used for `WorkspaceRetentionHours` (default 24) are deleted.
- **More than one instance:** the steps of one run can be picked up by different instances. Mount the same volume at `WorkingDirectory` on all of them (the image declares `/app/workspaces` as a volume), or run one instance.

Every result lists the files a job produced or found, so a later step can pass them on:

```json
{
  "workspaceId": "0193a0b0-...",
  "location": "workspace",
  "count": 1,
  "totalBytes": 18342,
  "files": [ { "name": "orders.csv", "path": "in/orders.csv", "size": 18342, "modified": "2026-12-10T06:00:02+00:00", "sourcePath": "/outbound/orders.csv" } ],
  "skipped": [],
  "deleted": [],
  "truncated": false
}
```

Workspace paths are relative (`in/orders.csv`); remote paths start with `/` and are relative to the endpoint's base path (`/outbound/orders.csv`). Both forms are accepted as input.

## Endpoints

Every job that touches a server takes an endpoint:

| Field | Description |
|---|---|
| `connection` | Name of a connection in `FileTransferWorker:Connections`. Leave empty to give the fields below. |
| `protocol` | `Sftp`, `Ftp`, `Ftps` (explicit TLS), `FtpsImplicit`, `Smb`, or `Local` (the workspace). |
| `host`, `port` | Port `0` = the default: SFTP 22, FTP/FTPS 21, implicit FTPS 990, SMB 445 (SMB always uses 445). |
| `username`, `password` | Use secret references: `{{secret:partner-sftp-password}}`. Empty user = anonymous FTP / guest SMB. |
| `privateKey`, `privateKeyPassphrase` | SFTP key authentication. Use secret references. |
| `hostKeyFingerprint` | SFTP: `SHA256:...` or MD5 `aa:bb:...`. Required unless `AllowUnknownHostKeys` is on. |
| `certificateFingerprint` | FTPS: SHA-256 (hex) of the server certificate to accept, e.g. a self-signed one. |
| `share`, `domain` | SMB share and the user's domain. |
| `basePath` | Folder the job's paths are relative to; the job cannot leave it with `..`. Starting with `/`: absolute; otherwise below the login folder. With a `connection`, it is a subfolder of the connection's base path. |

An empty endpoint is the workspace.

## Jobs

All jobs take `workspaceId`. Globs: `*` and `?` stay within a folder, `**` crosses folders (`**/*.csv` also matches `a.csv`), `[a-z]`, `[!x]`, `{csv,txt}`. A pattern without `/` matches file names; with `/` it matches the path below the listed folder.

Overwrite policies: `Overwrite`, `Skip`, `Fail`, `IfNewer` (unknown times count as newer), `IfSizeDiffers`. For transfers every decision is made before the first byte is written, so `Fail` leaves nothing half done.

| Job | Fields | Kestra equivalent |
|---|---|---|
| `FileListJob` | `endpoint`, `path` (`/`), `pattern`, `recursive`, `includeDirectories`, `failIfEmpty` | `fs.*.List` |
| `FileDownloadJob` | `endpoint`, `remotePath` (file or folder), `pattern`, `recursive`, `flatten`, `localPath` (workspace folder), `overwrite`, `deleteSourceAfter`, `failIfEmpty` | `fs.*.Download(s)` |
| `FileUploadJob` | `localPath` (workspace file or folder), `pattern`, `recursive`, `flatten`, `endpoint`, `remotePath` (folder, created when missing), `overwrite`, `deleteSourceAfter`, `failIfEmpty` | `fs.*.Upload(s)` |
| `FileCopyJob` | `source`, `sourcePath`, `pattern`, `recursive`, `flatten`, `target`, `targetPath`, `overwrite`, `deleteSourceAfter` (makes it a move between servers), `failIfEmpty` | sync / copy between endpoints |
| `FileMoveJob` | `endpoint`, `from`, `to` (a path, or a folder: ends with `/` or exists), `pattern`, `recursive`, `overwrite` (default `Fail`) | `fs.*.Move` |
| `FileDeleteJob` | `endpoint`, `path`, `pattern`, `recursive`, `deleteDirectory`, `errorOnMissing` (default `true`) | `fs.*.Delete` |
| `ArchiveCompressJob` | `format` (`Zip`, `TarGz`, `Tar`, `Gzip`), `sourcePath`, `pattern`, `recursive` (default `true`), `outputPath`, `compressionLevel`, `overwrite`, `deleteSources` | `compress.ArchiveCompress`, `FileCompress` |
| `ArchiveDecompressJob` | `path`, `format` (`Auto` by name and content), `outputPath`, `overwrite` (`Overwrite`, `Skip`, `Fail`), `deleteArchive` | `compress.ArchiveDecompress`, `FileDecompress` |
| `PgpEncryptJob` | `path`, `pattern`, `key` or `publicKeys`, `sign` with `privateKey`/`passphrase`, `armor`, `outputExtension` (`.pgp`), `outputPath`, `deleteSource` | `crypto.openpgp.Encrypt` |
| `PgpDecryptJob` | `path`, `pattern`, `key` or `privateKey`/`passphrase`, `verifySignature` with `senderPublicKey`, `outputPath`, `deleteSource` | `crypto.openpgp.Decrypt` |
| `PgpSignJob` | `path`, `pattern`, `key` or `privateKey`/`passphrase`, `mode` (`Detached` → `.sig`/`.asc`, `Attached` → `.pgp`/`.asc`, `Clear` → `.asc`), `armor`, `outputPath` | `crypto.openpgp.Sign` |
| `PgpVerifyJob` | `path`, `pattern`, `key` or `publicKey`, `mode`, `signatureExtension` (`.sig`), `extractContent`, `failOnInvalid` (default `true`) | verify |

PGP keys are ASCII-armored text. Give them as secret references (`"publicKeys": ["{{secret:partner-pgp-public}}"]`) or configure them on the worker and select them with `key`. A selected `key` cannot be mixed with keys in job data, except `senderPublicKey` for decryption.

### Example workflow: fetch, decrypt, unpack, archive

Every step is a job of this worker with `"workspaceId": "{{ run.id }}"`:

1. `FileDownloadJob`: `{ "endpoint": { "connection": "partner" }, "remotePath": "/outbound", "pattern": "*.zip.pgp", "localPath": "in", "deleteSourceAfter": true }`
2. `PgpDecryptJob`: `{ "path": "in", "pattern": "*.pgp", "key": "our-key", "deleteSource": true }`
3. `ArchiveDecompressJob`: `{ "path": "{{ steps.decrypt.result.files[0].path }}", "outputPath": "unpacked" }`
4. `FileUploadJob`: `{ "localPath": "unpacked", "pattern": "**/*.csv", "recursive": true, "endpoint": { "connection": "archive-share" }, "remotePath": "/incoming/{{ run.id }}" }`

## Configuration

```json
{
  "FileTransferWorker": {
    "WorkingDirectory": "./workspaces",
    "WorkspaceRetentionHours": 24,
    "AllowInlineConnections": true,
    "AllowedHosts": [],
    "AllowUnknownHostKeys": false,
    "AllowInvalidCertificates": false,
    "ConnectTimeoutSeconds": 30,
    "MaxFilesPerJob": 1000,
    "MaxListEntries": 10000,
    "MaxFileSizeBytes": 0,
    "MaxExtractedBytes": 10737418240,
    "MaxArchiveEntries": 100000,
    "Connections": {
      "partner": {
        "Protocol": "Sftp",
        "Host": "sftp.partner.com",
        "Username": "acme",
        "PrivateKeyFile": "/run/secrets/partner_key",
        "HostKeyFingerprint": "SHA256:Xr1+qO0nX0mY3...",
        "BasePath": "/outbound"
      },
      "archive-share": { "Protocol": "Smb", "Host": "fs01", "Share": "archive", "Domain": "CORP", "Username": "svc-milvaion" }
    },
    "PgpKeys": {
      "our-key": { "PrivateKeyFile": "/run/secrets/pgp_private.asc" }
    }
  }
}
```

| Setting | Default | Description |
|---|---|---|
| `WorkingDirectory` | `./workspaces` | Where workspaces live. Share it between instances. |
| `WorkspaceRetentionHours` | `24` | Unused workspaces are deleted after this. `0` = never. |
| `Connections` | `{}` | Named endpoints (fields as above, plus `PrivateKeyFile` and `Description`). Give passwords through environment variables (`FileTransferWorker__Connections__partner__Password`) or mounted files. |
| `PgpKeys` | `{}` | Named keys: `PublicKey`/`PublicKeyFile`, `PrivateKey`/`PrivateKeyFile`, `Passphrase`. |
| `AllowInlineConnections` | `true` | Whether job data may give its own host and credentials. |
| `AllowedHosts` | `[]` | Hosts inline endpoints may reach (`*` wildcards). Empty: any. |
| `AllowUnknownHostKeys` | `false` | Accept any SFTP host key when the endpoint has no fingerprint. |
| `AllowInvalidCertificates` | `false` | Accept FTPS certificates that do not validate when the endpoint pins none. |
| `ConnectTimeoutSeconds` | `30` | Connection and login timeout. |
| `MaxFilesPerJob` | `1000` | Most files one job handles. |
| `MaxListEntries` | `10000` | Most entries a listing reads, recursion included. |
| `MaxFileSizeBytes` | `0` | Largest file transferred. `0` = no limit. |
| `MaxExtractedBytes` | 10 GiB | Most bytes one decompression writes. |
| `MaxArchiveEntries` | `100000` | Most files one decompression writes. |

The worker checks its options at startup and refuses to start when one is broken.

## Security

- **Named connections cannot be redirected:** an endpoint that selects a connection and also gives a host, port, user, credential, fingerprint, share or domain is refused. Job data can only narrow the base path.
- **Paths cannot escape:** job paths are joined below the base path and `..` above it is refused. Workspace paths cannot leave the workspace, also not through links.
- **Host keys and certificates are checked.** SFTP needs a fingerprint by default; FTPS needs a valid certificate or a pinned SHA-256 fingerprint. Plain FTP logs a warning that credentials travel unencrypted.
- **Archives are unpacked safely:** entries that would land outside the target folder (zip slip) fail the job; links, hard links and devices in tar files and symbolic links in zip files are skipped; the size and entry limits stop archive bombs.
- **Atomic writes:** files are written to a temporary name and renamed, so a later step never reads half a file.
- Credentials and command data are never logged; locations are logged as `sftp://user@host:22/base`.
- Authentication failures, host key mismatches, missing paths and policy refusals fail without retries. Connection and transfer errors are retried.

## Run locally

```bash
dotnet run --project src/Workers/FileTransferWorker
```

## Docker

```bash
docker build -f src/Workers/FileTransferWorker/Dockerfile -t milvaion-file-transfer-worker .
docker run -v milvaion-workspaces:/app/workspaces milvaion-file-transfer-worker
```
