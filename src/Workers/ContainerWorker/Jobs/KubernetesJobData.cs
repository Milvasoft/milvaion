using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContainerWorker.Jobs;

/// <summary>
/// Job data for running a Kubernetes batch Job to completion: created from an image and command, or from a raw manifest.
/// </summary>
[JobDataForm("kubernetes-job")]
public class RunKubernetesJobData
{
    /// <summary>
    /// Namespace to create the Job in. Empty = the worker's default namespace.
    /// </summary>
    [Description("Namespace (empty = worker default; must be allowed by the worker)")]
    public string Namespace { get; set; }

    /// <summary>
    /// Image of the Job's container. Not used with <see cref="Manifest"/>.
    /// </summary>
    [Description("Container image, e.g. busybox:1.37 (not used with Manifest)")]
    public string Image { get; set; }

    /// <summary>
    /// Replaces the image's entrypoint, one item per argument.
    /// </summary>
    [Description("Command instead of the image's entrypoint, one item per argument (optional)")]
    public List<string> Command { get; set; }

    /// <summary>
    /// Arguments of the command, one item per argument.
    /// </summary>
    [Description("Arguments, one item per argument (optional)")]
    public List<string> Args { get; set; }

    /// <summary>
    /// Environment variables of the container. Values are written into the Job object, so anyone who can read Jobs
    /// in the namespace can read them.
    /// </summary>
    [Description("Environment variables (stored in the Job object, readable by anyone who can read Jobs in the namespace)")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>
    /// Files mounted into the container, by file name, through a ConfigMap that is deleted with the Job.
    /// </summary>
    [Description("Files mounted into the container (under /milvaion/files by default), file name -> content")]
    public Dictionary<string, string> InputFiles { get; set; }

    /// <summary>
    /// CPU request, e.g. <c>250m</c>.
    /// </summary>
    [Description("CPU request, e.g. 250m (optional)")]
    public string CpuRequest { get; set; }

    /// <summary>
    /// CPU limit, e.g. <c>1</c>.
    /// </summary>
    [Description("CPU limit, e.g. 1 (optional)")]
    public string CpuLimit { get; set; }

    /// <summary>
    /// Memory request, e.g. <c>128Mi</c>.
    /// </summary>
    [Description("Memory request, e.g. 128Mi (optional)")]
    public string MemoryRequest { get; set; }

    /// <summary>
    /// Memory limit, e.g. <c>512Mi</c>.
    /// </summary>
    [Description("Memory limit, e.g. 512Mi (optional)")]
    public string MemoryLimit { get; set; }

    /// <summary>
    /// Service account of the pod. Must be one the worker allows; empty = the namespace's default.
    /// </summary>
    [Description("Service account of the pod (empty = namespace default; must be allowed by the worker)")]
    public string ServiceAccountName { get; set; }

    /// <summary>
    /// Image pull secret names for private registries.
    /// </summary>
    [Description("Image pull secrets in the namespace (optional)")]
    public List<string> ImagePullSecrets { get; set; }

    /// <summary>
    /// Labels added to the Job and its pod.
    /// </summary>
    [Description("Labels added to the Job and its pod (optional)")]
    public Dictionary<string, string> Labels { get; set; }

    /// <summary>
    /// A complete batch/v1 Job manifest (YAML or JSON) instead of image and command. Only accepted if the worker allows
    /// raw manifests. Its name is replaced by a generated one.
    /// </summary>
    [Description("Raw batch/v1 Job manifest instead of Image/Command (only if the worker allows raw manifests)")]
    [CodeEditor(EditorKinds.Yaml)]
    public string Manifest { get; set; }

    /// <summary>
    /// Prefix of the generated Job name.
    /// </summary>
    [DefaultValue("milvaion-")]
    [Description("Prefix of the generated Job name")]
    public string NamePrefix { get; set; } = "milvaion-";

    /// <summary>
    /// Pod retries before the Job counts as failed.
    /// </summary>
    [DefaultValue(0)]
    [Description("Pod retries before the Job fails (Kubernetes backoffLimit)")]
    public int BackoffLimit { get; set; }

    /// <summary>
    /// Seconds the Job may run (Kubernetes activeDeadlineSeconds). 0 = only the job's execution timeout.
    /// </summary>
    [DefaultValue(0)]
    [Description("Seconds the Job may run (activeDeadlineSeconds; 0 = only the job's execution timeout)")]
    public int TimeoutSeconds { get; set; }

    /// <summary>
    /// Deletes the Job and its pods when it ends. When false, Kubernetes deletes them after the worker's TTL.
    /// </summary>
    [DefaultValue(true)]
    [Description("Delete the Job and its pods when it ends (otherwise they are kept until the worker's TTL)")]
    public bool DeleteOnCompletion { get; set; } = true;
}

/// <summary>
/// Result of a Kubernetes Job run.
/// </summary>
public class RunKubernetesJobResult
{
    /// <summary>
    /// Name of the Job.
    /// </summary>
    public string JobName { get; set; }

    /// <summary>
    /// Namespace of the Job.
    /// </summary>
    public string Namespace { get; set; }

    /// <summary>
    /// Pods the Job ran.
    /// </summary>
    public List<string> Pods { get; set; } = [];

    /// <summary>
    /// Exit code of the last pod's first container, when known.
    /// </summary>
    public int? ExitCode { get; set; }

    /// <summary>
    /// Values returned through <c>::milvaion-output::</c> lines in the logs.
    /// </summary>
    public Dictionary<string, JsonElement> Outputs { get; set; } = [];

    /// <summary>
    /// The end of the logs.
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// How long the Job ran.
    /// </summary>
    public long DurationMs { get; set; }
}

/// <summary>
/// Job data for applying manifests, like <c>kubectl apply --server-side</c>.
/// </summary>
[JobDataForm("kubectl-apply")]
public class KubectlApplyJobData
{
    /// <summary>
    /// One or more manifests, YAML documents separated by <c>---</c> or a JSON object.
    /// </summary>
    [Required]
    [Description("Manifests to apply, YAML documents separated by ---")]
    [CodeEditor(EditorKinds.Yaml)]
    public string Manifest { get; set; }

    /// <summary>
    /// Namespace for namespaced objects whose manifest names none. Empty = the worker's default namespace.
    /// </summary>
    [Description("Namespace for objects whose manifest names none (empty = worker default)")]
    public string Namespace { get; set; }

    /// <summary>
    /// Takes over fields another manager owns instead of failing (<c>--force-conflicts</c>).
    /// </summary>
    [DefaultValue(false)]
    [Description("Take over fields owned by another manager (--force-conflicts)")]
    public bool ForceConflicts { get; set; }

    /// <summary>
    /// Validates on the server without changing anything (<c>--dry-run=server</c>).
    /// </summary>
    [DefaultValue(false)]
    [Description("Only validate on the server, change nothing (--dry-run=server)")]
    public bool DryRun { get; set; }
}

/// <summary>
/// Result of an apply.
/// </summary>
public class KubectlApplyResult
{
    /// <summary>
    /// The objects applied, in order.
    /// </summary>
    public List<AppliedObject> Applied { get; set; } = [];

    /// <summary>
    /// Whether it was a dry run.
    /// </summary>
    public bool DryRun { get; set; }
}

/// <summary>
/// An object that was applied.
/// </summary>
public class AppliedObject
{
    /// <summary>
    /// API version, e.g. <c>apps/v1</c>.
    /// </summary>
    public string ApiVersion { get; set; }

    /// <summary>
    /// Kind, e.g. <c>Deployment</c>.
    /// </summary>
    public string Kind { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Namespace; null for cluster-wide objects.
    /// </summary>
    public string Namespace { get; set; }
}

/// <summary>
/// Job data for restarting the pods of a workload, like <c>kubectl rollout restart</c>.
/// </summary>
[JobDataForm("kubernetes-rollout-restart")]
public class RolloutRestartJobData
{
    /// <summary>
    /// Kind of the workload.
    /// </summary>
    [DefaultValue(RolloutKind.Deployment)]
    [Description("Kind of the workload: Deployment, StatefulSet or DaemonSet")]
    public RolloutKind Kind { get; set; } = RolloutKind.Deployment;

    /// <summary>
    /// Name of the workload.
    /// </summary>
    [Required]
    [Description("Name of the workload")]
    public string Name { get; set; }

    /// <summary>
    /// Namespace of the workload. Empty = the worker's default namespace.
    /// </summary>
    [Description("Namespace (empty = worker default)")]
    public string Namespace { get; set; }

    /// <summary>
    /// Waits until the rollout has finished, like <c>kubectl rollout status</c>.
    /// </summary>
    [DefaultValue(true)]
    [Description("Wait until the rollout has finished")]
    public bool Wait { get; set; } = true;

    /// <summary>
    /// Seconds to wait for the rollout. 0 = only the job's execution timeout.
    /// </summary>
    [DefaultValue(600)]
    [Description("Seconds to wait for the rollout (0 = only the job's execution timeout)")]
    public int TimeoutSeconds { get; set; } = 600;
}

/// <summary>
/// Workload kinds that can be restarted.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RolloutKind
{
    /// <summary>
    /// apps/v1 Deployment.
    /// </summary>
    Deployment,

    /// <summary>
    /// apps/v1 StatefulSet.
    /// </summary>
    StatefulSet,

    /// <summary>
    /// apps/v1 DaemonSet.
    /// </summary>
    DaemonSet
}

/// <summary>
/// Result of a rollout restart.
/// </summary>
public class RolloutRestartResult
{
    /// <summary>
    /// Kind of the workload.
    /// </summary>
    public string Kind { get; set; }

    /// <summary>
    /// Name of the workload.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Namespace of the workload.
    /// </summary>
    public string Namespace { get; set; }

    /// <summary>
    /// Value of the restartedAt annotation that was set.
    /// </summary>
    public string RestartedAt { get; set; }

    /// <summary>
    /// Whether the rollout finished (false when not waited for).
    /// </summary>
    public bool Completed { get; set; }

    /// <summary>
    /// Last status message.
    /// </summary>
    public string Status { get; set; }
}
