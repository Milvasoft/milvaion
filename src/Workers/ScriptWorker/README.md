# Script Worker

Built-in Milvaion worker that runs inline code as a job, like Kestra's `scripts.*` tasks: Python, Node.js, PowerShell, Bash, POSIX sh and C#. You write the code in the job; the worker runs it in a fresh container, streams its output into the occurrence log and returns the values the code hands back as the job result, so workflow steps can use them.

### How it works

- Each run gets a **new container** from the image configured for the language (the `Docker` runner, the default). The code, the input files and a small run script are copied into `/work` through the Docker API, so the worker can itself run in a container or talk to a remote Docker host without a shared folder.
- **Dependencies** are installed first: `pip install --target` for Python, `npm install` for Node, `#:package` directives for C#.
- **C#** runs as a .NET file-based app (`dotnet run main.cs`). The worker puts `#:property PublishAot=false` at the top of the file, after a shebang if there is one, so reflection works as in a normal app: `JsonSerializer.Serialize(new { joined })` prints outputs without a source generator. A script that writes its own `#:property PublishAot=...` keeps it. Line numbers in a C# stack trace are one higher than in the code because of that line.
- **Input files and environment values** may be filled by an expression that gives an object, array or number: the file gets its JSON text (`{{ steps.read_file.result.rows }}` becomes `[{"name":"Ada",...}]`).
- Every **output line** goes to the occurrence log as it is written. Standard error lines are logged as warnings.
- **Outputs**: a line `::milvaion-output::{"key": value}` on standard output, or a JSON object written to the file in `$MILVAION_OUTPUTS_FILE`, becomes part of the job result. Kestra's `::{"outputs":{...}}::` lines work too. Output lines are not logged; only their keys are. The outputs file is copied out of the container after the run, up to `MaxOutputBytes`; when it is larger or the copy fails, the occurrence log says so and the run keeps the outcome its exit code gave, with the outputs of its `::milvaion-output::` lines.
- The **exit code** decides the outcome: `0` completes the job; anything else fails it and it is retried as `JobConsumers:ScriptJob` says.
- **Cancelling** the job, its execution timeout or the job's own `timeoutSeconds` kills the container. The container is always removed afterwards.
- The `Process` runner runs the code directly on the worker's machine instead. It is **off** unless `Script:AllowProcessRunner` is `true`.

### Job data

In the dashboard, pick the worker and the job `ScriptJob`.

```json
{
  "language": "Python",
  "code": "import os, json, requests\nr = requests.get('https://api.example.com/orders', headers={'Authorization': 'Bearer ' + os.environ['API_TOKEN']})\nprint('::milvaion-output::' + json.dumps({'count': len(r.json())}))",
  "dependencies": ["requests==2.32.3"],
  "environment": { "API_TOKEN": "{{secret:orders-api-token}}" },
  "inputFiles": { "config/settings.json": "{\"region\": \"eu\"}" },
  "arguments": ["--day", "2026-12-10"],
  "timeoutSeconds": 300
}
```

| Field | Default | Description |
|---|---|---|
| `language` | `Python` | `Python`, `Node`, `PowerShell`, `Bash`, `Sh` or `CSharp`. The code is saved as `main.py`, `main.js`, `main.ps1`, `main.sh` or `main.cs`. |
| `code` | | The code to run. |
| `commands` | | Shell lines run in order instead of starting the code directly, like Kestra's `Commands` tasks. `code`, if set, is still saved so a line can run it. |
| `dependencies` | | Packages to install first: pip specifiers, npm specs or NuGet `Id@Version`. Not supported for shells and PowerShell. |
| `environment` | | Environment variables. Values may hold `{{secret:name}}` references. Names starting with `MILVAION_` are reserved. |
| `inputFiles` | | Files written next to the code, relative path to content. |
| `arguments` | | Arguments passed to the code, one item per argument. |
| `runner` | `Docker` | `Docker` or `Process` (only if the worker allows it). |
| `image` | | Image instead of the language's default (only if the worker allows custom images). |
| `networkEnabled` | `true` | Network access for the container. Installing dependencies needs it. |
| `cpuLimit` | worker default | CPUs, e.g. `0.5`. |
| `memoryLimit` | worker default | Memory, e.g. `256m` or `2g`. |
| `timeoutSeconds` | `0` | Seconds before the run is stopped; `0` leaves only the job's execution timeout. |

The code sees `MILVAION_WORK_DIR` (its working folder) and `MILVAION_OUTPUTS_FILE`.

### Result

```json
{
  "ExitCode": 0,
  "Outputs": { "count": 42 },
  "Output": "the end of standard output",
  "DurationMs": 5120,
  "Runner": "Docker",
  "Image": "python:3.13-slim"
}
```

### Configuration

```json
{
  "Script": {
    "AllowProcessRunner": false,
    "AllowDependencies": true,
    "MaxLoggedLines": 1000,
    "MaxOutputBytes": 1048576,
    "MaxInputBytes": 10485760,
    "MaxTimeoutSeconds": 0,
    "Docker": {
      "Endpoint": "unix:///var/run/docker.sock",
      "Images": { "Python": "python:3.13-slim", "Node": "node:24-slim" },
      "AllowCustomImages": false,
      "AllowedImagePrefixes": [],
      "PullPolicy": "IfNotPresent",
      "AllowNetwork": true,
      "NetworkMode": "bridge",
      "DefaultCpuLimit": 1,
      "MaxCpuLimit": 4,
      "DefaultMemoryLimit": "512m",
      "MaxMemoryLimit": "4g",
      "PidsLimit": 512,
      "DropCapabilities": true,
      "NoNewPrivileges": true,
      "User": "",
      "KeepContainers": false
    },
    "Process": {
      "InheritEnvironment": false,
      "ShellFileName": "/bin/sh",
      "ShellArguments": ["-c"]
    }
  }
}
```

| Setting | Default | Description |
|---|---|---|
| `AllowProcessRunner` | `false` | Lets jobs run code directly on the worker's machine, as the worker's user, without a container. |
| `AllowDependencies` | `true` | Lets jobs install packages. |
| `WorkRoot` | `<temp>/milvaion-scripts` | Where the Process runner creates its per-run folders (deleted after each run). |
| `MaxLoggedLines` | 1000 | Output lines logged per run; the rest are counted. |
| `MaxOutputBytes` | 1 MiB | Most bytes of outputs per run. |
| `MaxInputBytes` | 10 MiB | Most bytes of code and input files per job. |
| `MaxTimeoutSeconds` | 0 | Upper bound for a job's `timeoutSeconds`; also the timeout of jobs that set none. 0 = none. |
| `Docker:Endpoint` | `DOCKER_HOST` or the platform default | Docker Engine endpoint. |
| `Docker:Images` | see above | Image per language. Defaults: `python:3.13-slim`, `node:24-slim`, `mcr.microsoft.com/powershell:lts-ubuntu-22.04`, `bash:5`, `alpine:3.22`, `mcr.microsoft.com/dotnet/sdk:10.0`. Every image needs `/bin/sh`. |
| `Docker:AllowCustomImages` | `false` | Lets job data choose the image. |
| `Docker:AllowedImagePrefixes` | empty (any) | Prefixes a custom image must start with. End a registry with `/`. |
| `Docker:PullPolicy` | `IfNotPresent` | `IfNotPresent`, `Always` or `Never`. |
| `Docker:AllowNetwork` | `true` | When false every run gets network mode `none`. |
| `Docker:NetworkMode` | `bridge` | Network runs with network access join. `host` is refused. |
| `Docker:DefaultCpuLimit` / `MaxCpuLimit` | 1 / 4 | CPU limit and the most a job may ask for. |
| `Docker:DefaultMemoryLimit` / `MaxMemoryLimit` | `512m` / `4g` | Memory limit and the most a job may ask for. Swap is not added. |
| `Docker:PidsLimit` | 512 | Most processes per container. |
| `Docker:DropCapabilities` | `true` | Drops every Linux capability. |
| `Docker:NoNewPrivileges` | `true` | Sets `no-new-privileges`. |
| `Docker:User` | image default | User the code runs as, e.g. `1000:1000`. |
| `Docker:KeepContainers` | `false` | Keeps containers for debugging. |
| `Process:Executables` | `python3`, `node`, `npm`, `pwsh`, `bash`, `sh`, `dotnet` | Program per tool for the Process runner. |
| `Process:ShellFileName` / `ShellArguments` | `/bin/sh` / `["-c"]` | Shell that runs `commands` lines on the worker. |
| `Process:InheritEnvironment` | `false` | Whether runs see the worker's variables. When false they get only `PassThroughVariables` (PATH, HOME, temp folders, ...). |
| `Process:InheritedVariableDenyList` | worker settings and credential-like names | Withheld even when inheriting. |

The worker checks the configuration at startup and refuses to start if it is broken.

### Security

- **The container is the boundary.** Code runs as the image's user in a container with no capabilities, `no-new-privileges`, a process limit, CPU and memory limits, and no access to the worker's files or environment. Turn `AllowNetwork` off if scripts must not reach the network.
- **Access to the Docker socket is root on the Docker host.** Whoever controls this worker's configuration controls the host. Prefer a socket proxy that allows only the container endpoints, or a dedicated Docker host for script runs.
- **Secrets** come from Milvaion's secret references (`{{secret:name}}`) in `environment`, `arguments` or `inputFiles`. They are resolved when the job is sent to the worker and are never stored in the job. Do not print them: the API masks values it resolved, but cannot recognize transformed ones.
- **Arguments, environment values and output values are never logged**, only the language, image and output keys.
- **Dependencies** cannot start with `-`, so a package spec can never become a pip or npm option such as `--index-url`.
- **The Process runner** gives job authors the worker's own user on its machine. Keep it off unless every job author is trusted.

### Running it

The image `milvasoft/milvaion-script-worker` needs the Docker socket:

```yaml
script-worker:
  image: milvasoft/milvaion-script-worker:latest
  volumes:
    - /var/run/docker.sock:/var/run/docker.sock
  group_add:
    - "${DOCKER_GID}"   # gid of the docker group on the host, so the non-root worker can use the socket
```

The worker runs up to `JobConsumers:ScriptJob:MaxParallelJobs` scripts at once (default 4). `MaxRetries` defaults to 0: a script with side effects is not run twice unless you ask for it.
