---
id: kubernetes-operator
title: "Kubernetes Operator"
sidebar_label: "Kubernetes Operator"
sidebar_position: 126
description: "Manage Fulow jobs, workflows and exclusion calendars as Kubernetes resources: FulowJob, FulowWorkflow and FulowCalendar, applied by the Fulow operator with GitOps tools such as Argo CD and Flux."
keywords: [fulow operator, fulow crd, kubernetes job scheduler operator, gitops jobs, argo cd jobs, flux workflows, fulowjob, fulowworkflow]
---

# Kubernetes Operator

The Fulow operator lets you keep jobs, workflows and exclusion calendars as Kubernetes resources, next to the
Deployments and ConfigMaps of the services they belong to. `kubectl apply`, Argo CD or Flux create and change them, and
the operator makes Fulow match: it applies each resource through the API, writes the result to the resource's
status, and deletes the job, workflow or calendar when you delete the resource.

The operator is free and open source like the rest of Fulow, and it works with every edition of Kubernetes 1.25 or
later.

| Kind | Short name | What it holds |
|---|---|---|
| `FulowJob` | `mjob` | A scheduled job. The spec is the `spec` of a `kind: Job` document of the [fulow CLI](29-jobs-as-code.md). |
| `FulowWorkflow` | `mwf` | A workflow. The spec is the `spec` of a `kind: Workflow` document of the CLI. |
| `FulowCalendar` | `mcal` | An [exclusion calendar](31-scheduling.md): days on which the jobs that use it do not run. |

The API group is `fulow.dev`, version `v1alpha1`. The fields may still change before `v1`.

## How It Works

The operator runs in the cluster with an [API key](24-api-keys.md). For every resource it builds the same
`apiVersion: fulow/v1` document the CLI reads and runs `fulow apply` with it; the CLI is part of the operator
image. So a resource is planned exactly like a YAML file of the CLI: jobs and workflows are matched by name, workflow
steps by key and the jobs they run by name, a workflow edited in the dashboard is not overwritten without asking, and
a job whose worker changed is not re-created without asking. Calendars go through the calendar endpoints of the API.

Each resource is applied with its own managed tag, `k8s:<namespace>/<name>`, which you see on the job or workflow in
the dashboard. The tag is how the operator knows what a resource created: deleting the resource deletes the jobs and
workflows with its tag, and nothing else.

A resource is applied when it is created or changed, and again every `reapplyMinutes` (10 by default) even when it
did not change. Edits made in the dashboard to an operator-managed job are therefore undone within that time: change
the resource instead. A failed apply is retried after 10 seconds, then 20, 40 and so on up to five minutes, and right
away when you edit the resource.

## Install

The operator is part of the Helm chart and off by default.

1. Create an API key under **Settings → API keys** with these permissions, in the project the resources belong to:

   | Resources | Permissions |
   |---|---|
   | `FulowJob` | `ScheduledJobManagement.List`, `.Detail`, `.Create`, `.Update`, `.Delete` |
   | `FulowWorkflow` | `WorkflowManagement.List`, `.Detail`, `.Create`, `.Update`, `.Delete`, plus `ScheduledJobManagement.List`; `WorkflowManagement.Trigger` for workflows with webhook triggers |
   | `FulowCalendar` | `ExclusionCalendarManagement.List`, `.Detail`, `.Create`, `.Update`, `.Delete` |

2. Store it in a Secret:

   ```bash
   kubectl -n fulow create secret generic fulow-operator --from-literal=operator-api-key='<key>'
   ```

3. Turn the operator on:

   ```yaml
   operator:
     enabled: true
     existingSecret: fulow-operator
     # Namespaces whose resources it applies. Empty: the release namespace only.
     watchNamespaces: [team-billing, team-reports]
     # Or every namespace, with a ClusterRole:
     # clusterWide: true
   ```

   ```bash
   helm upgrade --install fulow oci://ghcr.io/milvasoft/charts/fulow -n fulow -f values.yaml
   ```

The chart installs the three CRDs, a ServiceAccount with a Role in each watched namespace (or a ClusterRole), and a
Deployment with one pod. The operator calls the release's API Service; set `operator.fulowUrl` to point it at a
Fulow elsewhere. `operator.project` makes the API refuse the key if it belongs to another project.

The CRDs are kept when the release is uninstalled, because deleting a CRD deletes every resource of that kind. If
another release already installed them, set `operator.installCRDs: false`.

One operator applies the resources of one Fulow project. For several projects, install the chart once per project
with the operator watching that project's namespaces and `installCRDs: false` on all but one.

## A Job

```yaml
apiVersion: fulow.dev/v1alpha1
kind: FulowJob
metadata:
  name: nightly-invoice-report
  namespace: team-billing
spec:
  description: Sends yesterday's invoices to finance
  tags: [billing, reports]
  worker: reporter-worker
  jobName: InvoiceReportJob
  cron: "0 0 2 * * *"
  timeZone: Europe/Istanbul
  concurrencyPolicy: Skip
  jobData:
    recipients: [finance@example.com]
    format: pdf
  executionTimeoutSeconds: 900
```

The fields are those of the CLI, listed in [Jobs as Code](29-jobs-as-code.md#describe-jobs-in-yaml); `fulow schema`
prints them too. The CLI checks them when the resource is applied, so a typo shows up in the resource's status rather
than at `kubectl apply`.

The job's name in Fulow is the resource name. For a name Kubernetes does not allow (capitals, spaces), set the
`fulow.dev/name` annotation:

```yaml
metadata:
  name: invoice-report
  annotations:
    fulow.dev/name: "Invoice report (EU)"
```

Changing the annotation renames by replacement: the job is created under the new name and the old one is deleted with
its run history, the same as renaming a job in a CLI file and running `apply --prune`.

## A Workflow

```yaml
apiVersion: fulow.dev/v1alpha1
kind: FulowWorkflow
metadata:
  name: order-sync
  namespace: team-billing
spec:
  description: Pulls new orders and posts them to the ERP
  schedule:
    cron: "0 */15 * * * *"
  steps:
    - key: fetch
      job: fetch-orders            # the job's name in Fulow
    - key: post
      job: post-to-erp
  edges:
    - from: fetch
      to: post
```

The spec is the `spec` of a CLI workflow document; export an existing workflow with
`fulow export --kind workflow --name "Order sync"` and copy its `spec`. Steps refer to jobs by name, so the jobs can
be `FulowJob` resources, jobs from the CLI or jobs made in the dashboard. If a job does not exist yet, the workflow
fails with that error and is retried until it does, so the order in which you apply the resources does not matter.

## A Calendar

```yaml
apiVersion: fulow.dev/v1alpha1
kind: FulowCalendar
metadata:
  name: tr-holidays
  namespace: team-billing
spec:
  description: Public holidays and the year-end shutdown
  dates: ["2027-01-01", "2027-04-23", "2027-05-01"]
  dateRanges:
    - start: "2027-12-27"
      end: "2027-12-31"
      label: Year-end shutdown
  weekdays: [Saturday, Sunday]     # or 0-6, 0 = Sunday
```

A calendar with the same name made in the dashboard is taken over by the resource. Jobs pick their calendars in the
dashboard; the CLI's job documents do not have a calendar field yet. A calendar that jobs still use cannot be deleted:
the resource stays in `Deleting` with the names of those jobs in its status until they no longer use it.

## Status

```bash
kubectl get mjob,mwf,mcal -n team-billing
```

```text
NAME                                                  PHASE    APPLIED   AGE
fulowjob.fulow.dev/nightly-invoice-report       Ready    3         2d
fulowworkflow.fulow.dev/order-sync              Failed   1         2d
```

`kubectl get -o wide` adds the error column. The status fields are:

| Field | Meaning |
|---|---|
| `phase` | `Ready`: Fulow matches the spec. `Failed`: the last apply failed. `Deleting`: the resource is being deleted and the item in Fulow could not be deleted yet. |
| `appliedGeneration` | The `metadata.generation` that is applied in Fulow: the version of the spec Fulow runs. |
| `observedGeneration` | The generation the last attempt was made for. Larger than `appliedGeneration` while a change fails. |
| `lastError` | Why the last attempt failed, as the CLI or the API said it. Empty after a success. |
| `message` | What the last apply did, for example `updated  nightly-invoice-report`. |
| `lastAppliedTime`, `lastAttemptTime`, `failures` | When it was applied, when it was last tried, and failed attempts in a row. |
| `fulowName`, `fulowId` | The item in Fulow. |

A failed change leaves the previous version running in Fulow: `appliedGeneration` tells you which one.

## Annotations

| Annotation | Effect |
|---|---|
| `fulow.dev/name` | Name of the job, workflow or calendar in Fulow, when it differs from the resource name. |
| `fulow.dev/allow-replace: "true"` | Lets the operator delete and re-create a job whose `worker`, `external` or `externalJobId` changed. This drops the job's run history; without it such a change fails. Workflow steps that run the job are moved to the new one first. |
| `fulow.dev/force: "true"` | Overwrites a workflow that was changed in the dashboard since the operator applied it, or that has an unpublished draft (the draft is discarded). Without it such a workflow is left alone and the resource fails. |
| `fulow.dev/deletion-policy: orphan` | Deleting the resource leaves the item in Fulow. Its managed tag stays; remove it in the dashboard if you want to manage the item by hand. |

## Moving Existing Jobs to Resources

Export the jobs with the CLI and turn each document into a resource: `apiVersion: fulow.dev/v1alpha1`,
`kind: FulowJob`, a Kubernetes-safe `metadata.name` (with the `fulow.dev/name` annotation for the real name) and
the same `spec`. The first apply finds each job by name, adds the resource's managed tag and changes nothing else.

Do not manage the same job with the operator and with the CLI or Terraform: each would undo the other's changes.

## Settings

| Value | Default | Description |
|---|---|---|
| `operator.enabled` | `false` | Install the operator. |
| `operator.installCRDs` | `true` | Install the CRDs (kept on uninstall). |
| `operator.image.repository` / `tag` | `milvasoft/fulow-operator` / `1.0.0` | Image. |
| `operator.fulowUrl` | the release's API Service | Address of the Fulow API. |
| `operator.apiKey` / `existingSecret` / `existingSecretKey` | `""` / `""` / `operator-api-key` | The API key. |
| `operator.project` | `""` | Project the key must belong to. |
| `operator.clusterWide` | `false` | Watch every namespace, with a ClusterRole. |
| `operator.watchNamespaces` | `[]` | Namespaces to watch; empty means the release namespace. |
| `operator.resyncSeconds` | `60` | How often every resource is listed again. Retries and re-applies are checked then. |
| `operator.reapplyMinutes` | `10` | Re-apply unchanged resources after this long. |
| `operator.commandTimeoutSeconds` | `300` | Longest a single apply may run. |

The operator runs one pod with the `Recreate` strategy, so two operators never apply the same resources at once.
It handles one resource at a time.

## Running It Elsewhere

The operator is a plain .NET program and also runs outside the chart, for example against a remote cluster from a
workstation: it uses the in-cluster ServiceAccount when it has one, and `~/.kube/config` otherwise. Its settings come
from environment variables: `Operator__FulowUrl`, `Operator__ApiKey`, `Operator__Project`,
`Operator__WatchNamespaces__0`, `Operator__CliPath` (path of the `fulow` CLI) and the others above. The CRDs are in
the chart: `helm template fulow oci://ghcr.io/milvasoft/charts/fulow --set operator.enabled=true --set operator.apiKey=x --show-only templates/operator-crds.yaml`.
