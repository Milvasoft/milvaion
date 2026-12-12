namespace ContainerWorker.Options;

/// <summary>
/// Configuration options for the Container Worker.
/// </summary>
/// <remarks>
/// Running a container through the Docker socket, or creating objects in a cluster, is as powerful as the socket or the
/// worker's Kubernetes identity. Each family of jobs can be turned off, and the risky parts (host mounts, raw manifests,
/// apply) are off until configured.
/// </remarks>
public class ContainerWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "ContainerWorker";

    /// <summary>
    /// Output lines written to the occurrence log per job; the rest are counted but not logged. Default: 1000.
    /// </summary>
    public int MaxLoggedLines { get; set; } = 1000;

    /// <summary>
    /// Most bytes of outputs (<c>::milvaion-output::</c> lines and the outputs file) one run may return. Default: 1 MiB.
    /// </summary>
    public int MaxOutputBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Characters of standard output kept in the job result (the end of it). Default: 8192.
    /// </summary>
    public int MaxResultOutputChars { get; set; } = 8192;

    /// <summary>
    /// Settings of the Docker job (RunContainerJob).
    /// </summary>
    public DockerOptions Docker { get; set; } = new();

    /// <summary>
    /// Settings of the Kubernetes jobs (RunKubernetesJob, KubectlApplyJob, RolloutRestartJob).
    /// </summary>
    public KubernetesOptions Kubernetes { get; set; } = new();
}

/// <summary>
/// Settings of RunContainerJob.
/// </summary>
public class DockerOptions
{
    /// <summary>
    /// Whether RunContainerJob runs at all. Default: true.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Docker Engine endpoint, e.g. <c>unix:///var/run/docker.sock</c> or <c>tcp://docker-proxy:2375</c>. Empty uses
    /// <c>DOCKER_HOST</c> or the platform's default socket.
    /// </summary>
    public string Endpoint { get; set; }

    /// <summary>
    /// Prefixes an image must start with, e.g. <c>registry.example.com/jobs/</c> (end a registry prefix with <c>/</c>).
    /// Empty = any image. Default: empty.
    /// </summary>
    public List<string> AllowedImagePrefixes { get; set; } = [];

    /// <summary>
    /// Whether containers may have network access. When false every container gets network mode <c>none</c>. Default: true.
    /// </summary>
    public bool AllowNetwork { get; set; } = true;

    /// <summary>
    /// Network a container joins when its job data names none. Default: <c>bridge</c>.
    /// </summary>
    public string DefaultNetworkMode { get; set; } = "bridge";

    /// <summary>
    /// Other Docker networks job data may name, e.g. a compose network of the services a job talks to. <c>host</c> is
    /// never allowed. Default: empty.
    /// </summary>
    public List<string> AllowedNetworks { get; set; } = [];

    /// <summary>
    /// Lets job data bind-mount folders of the Docker host. A container that mounts the wrong folder can read or change
    /// anything in it, so leave it off unless <see cref="AllowedHostPaths"/> lists only folders meant for jobs. Default: false.
    /// </summary>
    public bool AllowHostMounts { get; set; }

    /// <summary>
    /// Host folders (and their subfolders) job data may mount when <see cref="AllowHostMounts"/> is on. A mount outside
    /// all of them is refused. Default: empty, which refuses every mount.
    /// </summary>
    public List<string> AllowedHostPaths { get; set; } = [];

    /// <summary>
    /// Lets job data choose the user the container runs as. Default: true.
    /// </summary>
    public bool AllowCustomUser { get; set; } = true;

    /// <summary>
    /// CPUs a container gets when its job data sets none. 0 = no limit. Default: 0.
    /// </summary>
    public double DefaultCpuLimit { get; set; }

    /// <summary>
    /// Most CPUs job data may ask for. 0 = no bound. Default: 0.
    /// </summary>
    public double MaxCpuLimit { get; set; }

    /// <summary>
    /// Memory a container gets when its job data sets none, e.g. <c>512m</c>. Empty = no limit. Default: empty.
    /// </summary>
    public string DefaultMemoryLimit { get; set; }

    /// <summary>
    /// Most memory job data may ask for, e.g. <c>8g</c>. Empty = no bound. Default: empty.
    /// </summary>
    public string MaxMemoryLimit { get; set; }

    /// <summary>
    /// Most processes in one container. 0 = no limit. Default: 1024.
    /// </summary>
    public long PidsLimit { get; set; } = 1024;

    /// <summary>
    /// Sets <c>no-new-privileges</c> on every container. Default: true.
    /// </summary>
    public bool NoNewPrivileges { get; set; } = true;

    /// <summary>
    /// Drops every Linux capability from every container. Safer, but some images need capabilities. Default: false.
    /// </summary>
    public bool DropCapabilities { get; set; }

    /// <summary>
    /// Keeps containers after the run for debugging instead of removing them. Default: false.
    /// </summary>
    public bool KeepContainers { get; set; }

    /// <summary>
    /// Folder inside the container the job's input files are copied into. Default: <c>/milvaion/files</c>.
    /// </summary>
    public string InputFilesPath { get; set; } = "/milvaion/files";

    /// <summary>
    /// Settings of the service container jobs (StartServiceContainerJob, StopServiceContainerJob).
    /// </summary>
    public ServiceContainerOptions Services { get; set; } = new();
}

/// <summary>
/// Settings of containers that keep running for later steps, such as a headless browser for a scrape step.
/// </summary>
public class ServiceContainerOptions
{
    /// <summary>
    /// Whether StartServiceContainerJob runs. Default: true (once Docker is enabled).
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Address other workers reach the Docker host at, e.g. <c>10.0.0.12</c>. When set, the service's port is published
    /// on <see cref="PublishAddress"/> of the Docker host and the endpoint is <c>http://AdvertisedHost:hostPort</c>.
    /// Empty: nothing is published and the endpoint is the container's address on its Docker network, so only
    /// containers on that network (and the Docker host) reach it. Default: empty.
    /// </summary>
    public string AdvertisedHost { get; set; }

    /// <summary>
    /// Host address published ports bind to. Services such as a DevTools endpoint have no authentication, so keep it on
    /// an address only the workers reach. Default: <c>127.0.0.1</c>.
    /// </summary>
    public string PublishAddress { get; set; } = "127.0.0.1";

    /// <summary>
    /// Seconds a service container lives when its job data sets none. Default: 900.
    /// </summary>
    public int DefaultLifetimeSeconds { get; set; } = 900;

    /// <summary>
    /// Most seconds job data may ask for. Default: 3600.
    /// </summary>
    public int MaxLifetimeSeconds { get; set; } = 3600;

    /// <summary>
    /// Most service containers running at once on the Docker host; a start beyond it fails and is retried. Default: 10.
    /// </summary>
    public int MaxRunning { get; set; } = 10;

    /// <summary>
    /// Seconds between checks for expired service containers. Default: 30.
    /// </summary>
    public int ReaperIntervalSeconds { get; set; } = 30;
}

/// <summary>
/// Settings of the Kubernetes jobs.
/// </summary>
public class KubernetesOptions
{
    /// <summary>
    /// Whether the Kubernetes jobs run at all. Default: false.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// How the worker finds the cluster: <c>Auto</c> (in-cluster service account when running in a pod, otherwise
    /// the kubeconfig), <c>InCluster</c> or <c>KubeConfig</c>. Default: Auto.
    /// </summary>
    public KubernetesConfigMode ConfigMode { get; set; } = KubernetesConfigMode.Auto;

    /// <summary>
    /// Kubeconfig file for <c>KubeConfig</c> mode. Empty = <c>KUBECONFIG</c> or <c>~/.kube/config</c>.
    /// </summary>
    public string KubeConfigPath { get; set; }

    /// <summary>
    /// Kubeconfig context to use. Empty = the file's current context.
    /// </summary>
    public string Context { get; set; }

    /// <summary>
    /// Namespace used when job data names none. Default: <c>default</c>.
    /// </summary>
    public string DefaultNamespace { get; set; } = "default";

    /// <summary>
    /// Namespaces jobs may use. Empty = only <see cref="DefaultNamespace"/>. <c>*</c> allows every namespace the
    /// worker's identity can reach. Default: empty.
    /// </summary>
    public List<string> AllowedNamespaces { get; set; } = [];

    /// <summary>
    /// Whether RunKubernetesJob runs. Default: true (once Kubernetes is enabled).
    /// </summary>
    public bool AllowRunJob { get; set; } = true;

    /// <summary>
    /// Lets RunKubernetesJob take a raw batch/v1 Job manifest instead of image and command. A raw manifest can ask for
    /// anything a pod spec can (host paths, privileged containers) that the cluster's admission policies allow.
    /// Default: false.
    /// </summary>
    public bool AllowRawJobManifest { get; set; }

    /// <summary>
    /// Whether KubectlApplyJob runs. Applying manifests changes the cluster, so it is off by default. Default: false.
    /// </summary>
    public bool AllowApply { get; set; }

    /// <summary>
    /// Kinds KubectlApplyJob may apply. A manifest with any other kind is refused before anything is applied.
    /// <c>*</c> allows every kind. Default: common workload, config and networking kinds; no RBAC, no cluster-wide kinds.
    /// </summary>
    public List<string> AllowedApplyKinds { get; set; } =
    [
        "ConfigMap", "Secret", "Service", "Deployment", "StatefulSet", "DaemonSet", "Job", "CronJob", "Ingress",
        "HorizontalPodAutoscaler", "PersistentVolumeClaim", "ServiceAccount", "PodDisruptionBudget", "NetworkPolicy"
    ];

    /// <summary>
    /// Whether RolloutRestartJob runs. Default: true (once Kubernetes is enabled).
    /// </summary>
    public bool AllowRolloutRestart { get; set; } = true;

    /// <summary>
    /// Service accounts the pods of RunKubernetesJob may run as. Empty = job data cannot choose one and the namespace's
    /// default is used. Default: empty.
    /// </summary>
    public List<string> AllowedServiceAccounts { get; set; } = [];

    /// <summary>
    /// Field manager name used for server-side apply and patches. Default: <c>milvaion</c>.
    /// </summary>
    public string FieldManager { get; set; } = "milvaion";

    /// <summary>
    /// Seconds Kubernetes keeps a finished Job before deleting it, when the job data keeps it. Default: 600.
    /// </summary>
    public int JobTtlSecondsAfterFinished { get; set; } = 600;

    /// <summary>
    /// Seconds between status checks. Default: 2.
    /// </summary>
    public int PollIntervalSeconds { get; set; } = 2;

    /// <summary>
    /// Seconds a pod may stay Pending (pulling, scheduling) before the job fails. Default: 600.
    /// </summary>
    public int PodStartTimeoutSeconds { get; set; } = 600;

    /// <summary>
    /// Folder inside the pod the job's input files are mounted at. Default: <c>/milvaion/files</c>.
    /// </summary>
    public string InputFilesPath { get; set; } = "/milvaion/files";
}

/// <summary>
/// How the worker finds the Kubernetes cluster.
/// </summary>
public enum KubernetesConfigMode
{
    /// <summary>
    /// In-cluster when running in a pod, otherwise the kubeconfig.
    /// </summary>
    Auto,

    /// <summary>
    /// The pod's service account.
    /// </summary>
    InCluster,

    /// <summary>
    /// A kubeconfig file.
    /// </summary>
    KubeConfig
}
