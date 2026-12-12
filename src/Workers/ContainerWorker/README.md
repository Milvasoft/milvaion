# Container Worker

Built-in Milvaion worker for containers and Kubernetes, like Kestra's `docker.Run` and `kubernetes.*` tasks. It runs a container to completion on a Docker host, runs a Kubernetes Job, applies manifests and restarts workloads, with Milvaion's scheduling, live logs, retries, timeouts and alerts.

| Job | Like | What it does |
|---|---|---|
| `RunContainerJob` | `docker run` | Pulls the image, copies input files in, runs the container, streams its logs, turns the exit code into success or failure, removes the container. |
| `StartServiceContainerJob` | `docker run -d` | Starts a container that keeps running (a headless browser, a database for tests), waits until its port answers and returns its address for later steps. Removed by `StopServiceContainerJob` or when its lifetime ends. |
| `StopServiceContainerJob` | `docker rm -f` | Removes a container `StartServiceContainerJob` started (no other). |
| `RunKubernetesJob` | `kubectl create job` + `logs -f` | Creates a batch Job from an image and command (or a raw manifest), streams its pods' logs, waits until it completes or fails, deletes it. |
| `KubectlApplyJob` | `kubectl apply --server-side` | Applies one or more manifests with server-side apply. |
| `RolloutRestartJob` | `kubectl rollout restart` + `status` | Restarts a Deployment, StatefulSet or DaemonSet and waits for the rollout. |

Output lines go to the occurrence log. A line `::milvaion-output::{"key": value}` on standard output (or Kestra's `::{"outputs":{...}}::`) becomes part of the job result instead, so workflow steps can use it.

### RunContainerJob

```json
{
  "image": "registry.example.com/jobs/export:1.4",
  "command": ["export", "--since", "24h"],
  "environment": { "DB_PASSWORD": "{{secret:export-db-password}}" },
  "inputFiles": { "query.sql": "select * from orders" },
  "pullPolicy": "IfNotPresent",
  "registryCredentials": { "serverAddress": "registry.example.com", "username": "ci", "password": "{{secret:registry-token}}" },
  "memoryLimit": "1g",
  "cpuLimit": 1,
  "timeoutSeconds": 1800,
  "outputsFile": "/milvaion/outputs.json"
}
```

| Field | Default | Description |
|---|---|---|
| `image` | required | Image; `:latest` when no tag is given. |
| `entrypoint`, `command` | image's | One item per argument; nothing goes through a shell. |
| `environment` | | Variables; values may hold `{{secret:name}}`. |
| `inputFiles` | | Files copied in under `/milvaion/files` (configurable) before the start. |
| `volumes` | | `host:container[:ro]` mounts; only if the worker allows host mounts, below its allowed paths. |
| `workingDirectory`, `user` | image's | |
| `pullPolicy` | `IfNotPresent` | `IfNotPresent`, `Always` or `Never`. |
| `registryCredentials` | | For private registries. |
| `networkEnabled`, `network` | `true`, worker default | Network access and the network to join (must be allowed). |
| `cpuLimit`, `memoryLimit` | worker default | e.g. `0.5`, `512m`. |
| `timeoutSeconds` | `0` | Kills the container after this many seconds; 0 leaves only the job's execution timeout. |
| `successExitCodes` | `[0]` | Exit codes that mean success. |
| `outputsFile` | | JSON file in the container read as outputs after the run. |

Result: `ExitCode`, `Outputs`, `Output` (end of standard output), `Image`, `ContainerId`, `DurationMs`.

### Service containers

```json
{ "image": "chromedp/headless-shell:latest", "port": 9222, "memoryLimit": "1g", "lifetimeSeconds": 600 }
```

`StartServiceContainerJob` takes the image fields of `RunContainerJob` plus `port`, `readyCheck` (`Tcp` or `None`), `readyTimeoutSeconds` (60) and `lifetimeSeconds` (worker default). Result: `endpoint`, `host`, `port`, `containerId`, `containerName`, `image`, `expiresAt`. `StopServiceContainerJob` takes `{ "containerId": "{{ steps.browser.result.containerId }}" }`.

The endpoint is the container's address on its Docker network, or `http://<AdvertisedHost>:<published port>` when `ContainerWorker:Docker:Services:AdvertisedHost` is set (the port is then published on `PublishAddress`, `127.0.0.1` by default). A background check removes containers whose lifetime ended, every `ReaperIntervalSeconds`, found by their labels, so restarts do not leave them behind. Settings: `Services:Enabled`, `DefaultLifetimeSeconds` (900), `MaxLifetimeSeconds` (3600), `MaxRunning` (10). See the portal page "Browser Steps in Workflows" for a full workflow.
### RunKubernetesJob

```json
{
  "namespace": "batch",
  "image": "busybox:1.37",
  "command": ["sh", "-c"],
  "args": ["echo processing; echo '::milvaion-output::{\"rows\": 10}'"],
  "environment": { "MODE": "full" },
  "inputFiles": { "query.sql": "select 1" },
  "cpuRequest": "100m",
  "memoryLimit": "256Mi",
  "backoffLimit": 0,
  "timeoutSeconds": 900,
  "deleteOnCompletion": true
}
```

Or, if `Kubernetes:AllowRawJobManifest` is on, `"manifest"` with a complete batch/v1 Job in YAML; its name is replaced by a generated one and it must be in the job's namespace.

- The Job is named `<namePrefix><occurrence>-<random>` and labelled `app.kubernetes.io/managed-by=milvaion` and `milvaion.io/occurrence=<id>`.
- Input files go into a ConfigMap owned by the Job, mounted read-only at `/milvaion/files`.
- Pods run with `restartPolicy: Never`, and without a service account token unless an allowed `serviceAccountName` is set.
- Pods stuck in `Pending` longer than `PodStartTimeoutSeconds` (or with a fatal reason such as `InvalidImageName`) fail the job.
- Environment values are stored in the Job object, so anyone who can read Jobs in the namespace can read them. For secrets, use a Kubernetes Secret through a raw manifest.

Result: `JobName`, `Namespace`, `Pods`, `ExitCode`, `Outputs`, `Output`, `DurationMs`.

### KubectlApplyJob

```json
{
  "namespace": "web",
  "manifest": "apiVersion: v1\nkind: ConfigMap\nmetadata:\n  name: settings\ndata:\n  mode: full\n---\napiVersion: apps/v1\nkind: Deployment\n...",
  "forceConflicts": false,
  "dryRun": false
}
```

Every document is checked first (allowed kind, allowed namespace, valid name); if one fails, nothing is applied. Objects are applied in order with server-side apply as field manager `milvaion`. Result: `Applied` (kind, name, namespace of each) and `DryRun`.

Resource names are derived from the kind (`NetworkPolicy` → `networkpolicies`). Custom resources with irregular plurals are not supported.

### RolloutRestartJob

```json
{ "kind": "Deployment", "name": "web", "namespace": "web", "wait": true, "timeoutSeconds": 600 }
```

Sets the `kubectl.kubernetes.io/restartedAt` annotation on the pod template, then waits with the rules of `kubectl rollout status`. A Deployment past its progress deadline fails the job. Result: `Kind`, `Name`, `Namespace`, `RestartedAt`, `Completed`, `Status`.

### Configuration

| Setting | Default | Description |
|---|---|---|
| `ContainerWorker:MaxLoggedLines` | 1000 | Output lines logged per job. |
| `ContainerWorker:MaxOutputBytes` | 1 MiB | Most bytes of outputs per job. |
| `ContainerWorker:MaxResultOutputChars` | 8192 | End of standard output kept in the result. |
| `Docker:Enabled` | `true` | Turns `RunContainerJob` on or off. |
| `Docker:Endpoint` | `DOCKER_HOST` or the platform default | Docker Engine endpoint. |
| `Docker:AllowedImagePrefixes` | empty (any) | Prefixes an image must start with. End a registry with `/`. |
| `Docker:AllowNetwork` | `true` | When false every container gets network mode `none`. |
| `Docker:DefaultNetworkMode` | `bridge` | Network used when job data names none. |
| `Docker:AllowedNetworks` | empty | Other networks job data may join. `host` and `container:` are always refused. |
| `Docker:AllowHostMounts` | `false` | Lets job data bind-mount host folders. |
| `Docker:AllowedHostPaths` | empty | Host folders (and below) that may be mounted. `/` is refused. |
| `Docker:AllowCustomUser` | `true` | Lets job data set the container user. |
| `Docker:DefaultCpuLimit` / `MaxCpuLimit` | 0 / 0 | CPU limit and bound; 0 = none. With a bound and no limit, the bound applies. |
| `Docker:DefaultMemoryLimit` / `MaxMemoryLimit` | empty / empty | Memory limit and bound. |
| `Docker:PidsLimit` | 1024 | Most processes per container. |
| `Docker:NoNewPrivileges` | `true` | Sets `no-new-privileges`. |
| `Docker:DropCapabilities` | `false` | Drops every capability (some images need some). |
| `Docker:KeepContainers` | `false` | Keeps containers for debugging. |
| `Docker:InputFilesPath` | `/milvaion/files` | Where input files go. |
| `Kubernetes:Enabled` | `false` | Turns the Kubernetes jobs on. |
| `Kubernetes:ConfigMode` | `Auto` | `Auto`, `InCluster` or `KubeConfig`. |
| `Kubernetes:KubeConfigPath`, `Context` | `KUBECONFIG` / `~/.kube/config`, current context | For `KubeConfig` mode. |
| `Kubernetes:DefaultNamespace` | `default` | Namespace when job data names none. |
| `Kubernetes:AllowedNamespaces` | empty (only the default) | Other namespaces jobs may use; `*` = any. |
| `Kubernetes:AllowRunJob` | `true` | Turns `RunKubernetesJob` on or off. |
| `Kubernetes:AllowRawJobManifest` | `false` | Lets `RunKubernetesJob` take a raw Job manifest. |
| `Kubernetes:AllowApply` | `false` | Turns `KubectlApplyJob` on. |
| `Kubernetes:AllowedApplyKinds` | ConfigMap, Secret, Service, Deployment, StatefulSet, DaemonSet, Job, CronJob, Ingress, HorizontalPodAutoscaler, PersistentVolumeClaim, ServiceAccount, PodDisruptionBudget, NetworkPolicy | Kinds that may be applied; `*` = any. No RBAC or cluster-wide kinds by default. |
| `Kubernetes:AllowRolloutRestart` | `true` | Turns `RolloutRestartJob` on or off. |
| `Kubernetes:AllowedServiceAccounts` | empty | Service accounts job pods may run as. |
| `Kubernetes:FieldManager` | `milvaion` | Field manager for apply and patches. |
| `Kubernetes:JobTtlSecondsAfterFinished` | 600 | TTL set on created Jobs, a safety net if the worker does not delete them. |
| `Kubernetes:PollIntervalSeconds` | 2 | Seconds between status checks. |
| `Kubernetes:PodStartTimeoutSeconds` | 600 | Seconds a pod may stay Pending. |
| `Kubernetes:InputFilesPath` | `/milvaion/files` | Where input files are mounted. |

The worker checks the configuration at startup and refuses to start if it is broken.

### Security

- **The Docker socket is root on the Docker host.** Anyone who can create a `RunContainerJob` can run any image the prefixes allow. Restrict `AllowedImagePrefixes`, keep `AllowHostMounts` off, and prefer a socket proxy or a dedicated Docker host. Containers never run privileged and never get the host network.
- **The Kubernetes jobs act as the worker's identity.** Give its service account (or kubeconfig user) only the rights the jobs need in the allowed namespaces: create/get/list/delete Jobs, Pods (get/list), pods/log (get), ConfigMaps (create/delete); patch on the kinds you allow to apply; get and patch Deployments, StatefulSets and DaemonSets for restarts. The worker's allow lists are a second fence, not the first.
- **Secrets** come from Milvaion's secret references (`{{secret:name}}`) in job data, resolved only when the job is sent to this worker. Commands, arguments and environment values are never logged; registry passwords go only to the Docker Engine.

### Running it

```yaml
container-worker:
  image: milvasoft/milvaion-container-worker:latest
  volumes:
    - /var/run/docker.sock:/var/run/docker.sock
    # - ./kubeconfig:/app/kubeconfig:ro   # for Kubernetes:ConfigMode KubeConfig
  group_add:
    - "${DOCKER_GID}"   # gid of the docker group on the host
```

In a cluster, run it with a service account bound to a Role in each allowed namespace and set `ContainerWorker__Kubernetes__Enabled=true`.
