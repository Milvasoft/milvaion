# SSH Worker

Built-in Milvaion worker that runs commands on remote hosts over SSH, the equivalent of Kestra's `io.kestra.plugin.fs.ssh.Command`. It uses [SSH.NET](https://github.com/sshnet/SSH.NET).

- Commands run **in order**, each in its own SSH session, through the remote user's shell.
- Every **output line** goes to the occurrence log as it arrives. Standard error lines are logged as warnings.
- The **exit codes** decide the outcome. The result holds each command's exit code and the end of its output.
- **Host keys are verified.** A connection must give the server's fingerprint unless the worker is configured to accept unknown keys.
- **Cancelling** a job or a **timeout** sends a signal to the remote command and closes the session.

## Job: `RunSshCommandJob`

| Field | Default | Description |
|---|---|---|
| `connection` | | Name of a connection in `SshWorker:Connections`. Leave empty to give the host and credentials below. |
| `host`, `port`, `username` | port `22` | Target, when no connection is selected. |
| `password` | | Password. Use a secret reference: `{{secret:ssh-password}}`. |
| `privateKey` | | Private key (OpenSSH or PEM text). Use a secret reference. Escaped `\n` line breaks are accepted. |
| `privateKeyPassphrase` | | Passphrase of the key. Use a secret reference. |
| `hostKeyFingerprint` | | `SHA256:...` (from `ssh-keyscan -p 22 host \| ssh-keygen -lf -`) or MD5 `aa:bb:...`. Required unless `AllowUnknownHostKeys` is on. |
| `commands` | | Commands to run in order. Required. |
| `stopOnFirstFailure` | `true` | Skip the remaining commands after a failure. |
| `failOnNonZeroExitCode` | `true` | Fail the job when a command exits with a non-zero code. When off, the job completes and the result holds the codes. |
| `permanentFailureExitCodes` | `[]` | Exit codes that fail the job without retries. Other failures and timeouts are retried by the consumer's retry policy. |
| `environment` | | Variables exported before each command, e.g. `{ "APP_ENV": "prod" }`. |
| `workingDirectory` | | Directory each command starts in. |
| `commandTimeoutSeconds` | `0` | Seconds one command may run. `0` = `DefaultCommandTimeoutSeconds`. |

```json
{
  "connection": "web-prod",
  "commands": [ "cd /srv/app && git pull --ff-only", "systemctl restart app" ],
  "environment": { "RELEASE": "2026.12.10" },
  "permanentFailureExitCodes": [ 2 ]
}
```

With inline credentials (the API resolves secret references only in the message it sends to the worker):

```json
{
  "host": "10.0.4.17",
  "username": "deploy",
  "privateKey": "{{secret:deploy-key}}",
  "hostKeyFingerprint": "SHA256:Xr1+qO0nX0mY3...",
  "commands": [ "df -h /" ]
}
```

### Result

```json
{
  "host": "10.0.4.17",
  "success": true,
  "exitCode": 0,
  "skippedCommands": 0,
  "durationMs": 912,
  "commands": [
    { "index": 0, "exitCode": 0, "output": "Filesystem ...", "error": "", "outputTruncated": false, "timedOut": false, "durationMs": 640 }
  ]
}
```

A workflow step can read `steps.<key>.result.commands[0].output`.

### Environment variables

SSH servers usually refuse variables sent over the protocol (`AcceptEnv`), so they are written in front of each command as `export NAME='value';`. This needs a POSIX shell (sh, bash, zsh) as the remote user's shell. Values are single-quoted, so they are never expanded or run. Names must be letters, digits and underscores.

## Configuration

```json
{
  "SshWorker": {
    "AllowInlineConnections": true,
    "AllowedHosts": [ "*.example.internal", "10.0.4.*" ],
    "AllowUnknownHostKeys": false,
    "ConnectTimeoutSeconds": 30,
    "DefaultCommandTimeoutSeconds": 600,
    "MaxCommandTimeoutSeconds": 0,
    "MaxCommands": 100,
    "MaxLoggedLines": 1000,
    "MaxResultOutputChars": 8192,
    "Connections": {
      "web-prod": {
        "Description": "Production web server",
        "Host": "web1.example.internal",
        "Port": 22,
        "Username": "deploy",
        "PrivateKeyFile": "/run/secrets/deploy_key",
        "HostKeyFingerprint": "SHA256:Xr1+qO0nX0mY3..."
      }
    }
  }
}
```

| Setting | Default | Description |
|---|---|---|
| `Connections` | `{}` | Named connections: `Host`, `Port`, `Username`, `Password`, `PrivateKey`, `PrivateKeyFile`, `PrivateKeyPassphrase`, `HostKeyFingerprint`, `Description`. The names are offered in the job form. Give passwords and keys through environment variables (`SshWorker__Connections__web-prod__Password`) or mounted files, never in a committed file. |
| `AllowInlineConnections` | `true` | Whether job data may give its own host and credentials. |
| `AllowedHosts` | `[]` | Hosts inline connections may reach (`*` wildcards). Empty: any. Named connections are not checked. |
| `AllowUnknownHostKeys` | `false` | Accept any host key from a connection without `HostKeyFingerprint`. The accepted fingerprint is logged so it can be pinned. A given fingerprint is always checked. |
| `ConnectTimeoutSeconds` | `30` | Connection and login timeout. |
| `DefaultCommandTimeoutSeconds` | `600` | Per-command timeout when job data sets none. |
| `MaxCommandTimeoutSeconds` | `0` | Cap on the job's own timeout. `0` = none. |
| `MaxCommands` | `100` | Most commands per job. |
| `MaxLoggedLines` | `1000` | Output lines logged per job; the rest are counted. |
| `MaxResultOutputChars` | `8192` | Characters of each command's stdout and stderr kept in the result. |

The worker checks its options at startup and refuses to start when one is broken, for example a connection without a host or, while `AllowUnknownHostKeys` is off, without a fingerprint.

## Security

- A **named connection cannot be redirected**: job data that selects one and also gives a host, user, credential or fingerprint is refused, so the configured credentials only ever go to the configured host.
- **Host keys** are checked against the fingerprint; a mismatch fails the job without retries and logs the fingerprint the server sent.
- **Command text is not logged**, because it may contain resolved secrets. Only the command's position, exit code and output are. Output can still contain whatever the command prints, and the API masks secret values it resolved as a safety net.
- Authentication failures, host key mismatches and unreadable keys fail without retries. Connection errors and timeouts are retried.

## Run locally

```bash
dotnet run --project src/Workers/SshWorker
```

## Docker

```bash
docker build -f src/Workers/SshWorker/Dockerfile -t milvaion-ssh-worker .
```
