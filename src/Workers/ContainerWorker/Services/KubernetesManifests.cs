using ContainerWorker.Jobs;
using ContainerWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ContainerWorker.Services;

/// <summary>
/// Identity of a manifest: what it is and where it goes.
/// </summary>
public sealed record ManifestTarget(string ApiVersion, string Group, string Version, string Kind, string Plural, bool Namespaced, string Name, string Namespace);

/// <summary>
/// Parses, checks and generates Kubernetes manifests. Everything here works on JSON, so it needs no cluster.
/// </summary>
public static partial class KubernetesManifests
{
    /// <summary>
    /// Label put on every object the worker creates.
    /// </summary>
    public const string ManagedByLabel = "app.kubernetes.io/managed-by";

    /// <summary>
    /// Label holding the occurrence that created an object.
    /// </summary>
    public const string OccurrenceLabel = "milvaion.io/occurrence";

    /// <summary>
    /// Name of the container of a generated Job.
    /// </summary>
    public const string ContainerName = "main";

    /// <summary>
    /// Name of the volume holding the input files.
    /// </summary>
    public const string InputFilesVolume = "milvaion-files";

    /// <summary>
    /// Annotation <c>kubectl rollout restart</c> sets on the pod template.
    /// </summary>
    public const string RestartedAtAnnotation = "kubectl.kubernetes.io/restartedAt";

    private const int _maxConfigMapBytes = 1_000_000;

    [GeneratedRegex(@"^[a-z0-9]([-a-z0-9]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex DnsLabelRegex();

    [GeneratedRegex(@"^[a-z0-9]([-a-z0-9.]{0,251}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex DnsSubdomainRegex();

    [GeneratedRegex(@"^([+]?[0-9]+(\.[0-9]+)?|[+]?\.[0-9]+)(m|k|M|G|T|P|E|Ki|Mi|Gi|Ti|Pi|Ei|[eE][+-]?[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex QuantityRegex();

    [GeneratedRegex(@"^([a-z0-9]([-a-z0-9]*[a-z0-9])?(\.[a-z0-9]([-a-z0-9]*[a-z0-9])?)*/)?[A-Za-z0-9]([-A-Za-z0-9_.]{0,61}[A-Za-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex LabelKeyRegex();

    [GeneratedRegex(@"^(([A-Za-z0-9][-A-Za-z0-9_.]{0,61})?[A-Za-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex LabelValueRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_.\-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EnvNameRegex();

    [GeneratedRegex(@"^[-._a-zA-Z0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex ConfigMapKeyRegex();

    [GeneratedRegex(@"^[+-]?(0|[1-9][0-9]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex IntRegex();

    [GeneratedRegex(@"^0x[0-9a-fA-F]+$", RegexOptions.CultureInvariant)]
    private static partial Regex HexRegex();

    [GeneratedRegex(@"^0o[0-7]+$", RegexOptions.CultureInvariant)]
    private static partial Regex OctRegex();

    [GeneratedRegex(@"^[-+]?(\.[0-9]+|[0-9]+(\.[0-9]*)?)([eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex FloatRegex();

    // Kinds whose plural is not the lower-cased kind plus "s", and kinds that are not namespaced.
    private static readonly Dictionary<string, string> _irregularPlurals = new(StringComparer.Ordinal)
    {
        ["Endpoints"] = "endpoints",
        ["Ingress"] = "ingresses",
        ["IngressClass"] = "ingressclasses",
        ["NetworkPolicy"] = "networkpolicies",
        ["PodSecurityPolicy"] = "podsecuritypolicies",
        ["StorageClass"] = "storageclasses",
        ["PriorityClass"] = "priorityclasses",
        ["RuntimeClass"] = "runtimeclasses",
        ["EndpointSlice"] = "endpointslices",
        ["ResourceQuota"] = "resourcequotas",
        ["CustomResourceDefinition"] = "customresourcedefinitions",
    };

    private static readonly HashSet<string> _clusterScopedKinds = new(StringComparer.Ordinal)
    {
        "Namespace", "Node", "PersistentVolume", "ClusterRole", "ClusterRoleBinding", "StorageClass", "CustomResourceDefinition",
        "PriorityClass", "IngressClass", "RuntimeClass", "CSIDriver", "CSINode", "VolumeAttachment", "APIService",
        "MutatingWebhookConfiguration", "ValidatingWebhookConfiguration", "ValidatingAdmissionPolicy", "ValidatingAdmissionPolicyBinding",
        "PodSecurityPolicy", "CertificateSigningRequest", "FlowSchema", "PriorityLevelConfiguration", "ClusterIssuer",
    };

    #region Parsing

    /// <summary>
    /// Parses one or more YAML documents (or a JSON object) into JSON objects. Empty documents are skipped. Plain
    /// scalars become numbers, booleans and nulls as in YAML 1.2; quoted ones stay strings.
    /// </summary>
    public static List<JsonObject> ParseDocuments(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            throw new PermanentJobException("The manifest is empty.");

        var stream = new YamlStream();

        try
        {
            stream.Load(new StringReader(text));
        }
        catch (Exception ex) when (ex is YamlException or ArgumentException)
        {
            // ArgumentException: a key repeated in one mapping.
            throw new PermanentJobException($"The manifest is not valid YAML: {ex.Message}");
        }

        var documents = new List<JsonObject>();

        foreach (var document in stream.Documents)
        {
            var root = document.RootNode;

            if (root == null || root is YamlScalarNode { Value: null or "" })
                continue;

            if (ToJson(root) is not JsonObject json)
                throw new PermanentJobException("Every manifest document must be a mapping (an object).");

            documents.Add(json);
        }

        if (documents.Count == 0)
            throw new PermanentJobException("The manifest has no documents.");

        return documents;
    }

    /// <summary>
    /// Converts a YAML node to JSON.
    /// </summary>
    public static JsonNode ToJson(YamlNode node)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
            {
                var json = new JsonObject();

                foreach (var (key, value) in mapping.Children)
                {
                    if (key is not YamlScalarNode { Value: { } name })
                        throw new PermanentJobException("Manifest keys must be plain strings.");

                    if (json.ContainsKey(name))
                        throw new PermanentJobException($"Key '{name}' appears twice in one mapping.");

                    json[name] = ToJson(value);
                }

                return json;
            }
            case YamlSequenceNode sequence:
            {
                var json = new JsonArray();

                foreach (var item in sequence.Children)
                    json.Add(ToJson(item));

                return json;
            }
            case YamlScalarNode scalar:
                return ScalarToJson(scalar);
            default:
                throw new PermanentJobException($"Unsupported YAML node {node?.NodeType}.");
        }
    }

    private static JsonNode ScalarToJson(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        var tag = scalar.Tag.IsEmpty ? null : scalar.Tag.Value;

        if (tag == "tag:yaml.org,2002:str" || scalar.Style is ScalarStyle.SingleQuoted or ScalarStyle.DoubleQuoted or ScalarStyle.Literal or ScalarStyle.Folded)
            return JsonValue.Create(value);

        switch (value)
        {
            case "" or "~" or "null" or "Null" or "NULL":
                return null;
            case "true" or "True" or "TRUE":
                return JsonValue.Create(true);
            case "false" or "False" or "FALSE":
                return JsonValue.Create(false);
        }

        if (IntRegex().IsMatch(value) && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var integer))
            return JsonValue.Create(integer);

        if (HexRegex().IsMatch(value) && long.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return JsonValue.Create(hex);

        if (OctRegex().IsMatch(value))
        {
            try
            {
                return JsonValue.Create(Convert.ToInt64(value[2..], 8));
            }
            catch (OverflowException)
            {
                return JsonValue.Create(value);
            }
        }

        if (FloatRegex().IsMatch(value) && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
            return JsonValue.Create(number);

        return JsonValue.Create(value);
    }

    /// <summary>
    /// Reads what a manifest is and where it goes; <paramref name="defaultNamespace"/> is used for namespaced objects
    /// that name none.
    /// </summary>
    public static ManifestTarget Describe(JsonObject manifest, string defaultNamespace)
    {
        var apiVersion = manifest["apiVersion"]?.GetValueKind() == JsonValueKind.String ? manifest["apiVersion"]!.GetValue<string>() : null;
        var kind = manifest["kind"]?.GetValueKind() == JsonValueKind.String ? manifest["kind"]!.GetValue<string>() : null;

        if (string.IsNullOrWhiteSpace(apiVersion) || string.IsNullOrWhiteSpace(kind))
            throw new PermanentJobException("Every manifest needs apiVersion and kind.");

        if (kind.EndsWith("List", StringComparison.Ordinal))
            throw new PermanentJobException($"Kind '{kind}' is a list; write its items as separate documents.");

        var metadata = manifest["metadata"] as JsonObject ?? throw new PermanentJobException($"{kind} has no metadata.");
        var name = metadata["name"]?.GetValueKind() == JsonValueKind.String ? metadata["name"]!.GetValue<string>() : null;

        if (string.IsNullOrWhiteSpace(name))
            throw new PermanentJobException($"{kind} has no metadata.name (generateName cannot be applied).");

        var slash = apiVersion.IndexOf('/');
        var group = slash < 0 ? string.Empty : apiVersion[..slash];
        var version = slash < 0 ? apiVersion : apiVersion[(slash + 1)..];
        var namespaced = !_clusterScopedKinds.Contains(kind);

        string ns = null;

        if (namespaced)
        {
            ns = metadata["namespace"]?.GetValueKind() == JsonValueKind.String ? metadata["namespace"]!.GetValue<string>() : null;
            ns = string.IsNullOrWhiteSpace(ns) ? defaultNamespace : ns;
        }

        return new ManifestTarget(apiVersion, group, version, kind, PluralOf(kind), namespaced, name, ns);
    }

    /// <summary>
    /// The resource name (plural) of a kind, e.g. <c>Deployment</c> → <c>deployments</c>, <c>NetworkPolicy</c> →
    /// <c>networkpolicies</c>.
    /// </summary>
    public static string PluralOf(string kind)
    {
        if (_irregularPlurals.TryGetValue(kind, out var plural))
            return plural;

        var lower = kind.ToLowerInvariant();

        if (lower.EndsWith('s') || lower.EndsWith('x') || lower.EndsWith("ch") || lower.EndsWith("sh"))
            return lower + "es";

        if (lower.EndsWith('y') && lower.Length > 1 && !"aeiou".Contains(lower[^2]))
            return lower[..^1] + "ies";

        return lower + "s";
    }

    #endregion

    #region Policy

    /// <summary>
    /// The namespace a job uses: the requested one or the default, if the worker allows it.
    /// </summary>
    public static string ResolveNamespace(string requested, KubernetesOptions options)
    {
        var fallback = string.IsNullOrWhiteSpace(options.DefaultNamespace) ? "default" : options.DefaultNamespace.Trim();
        var ns = string.IsNullOrWhiteSpace(requested) ? fallback : requested.Trim();

        EnsureNamespaceAllowed(ns, options);

        return ns;
    }

    /// <summary>
    /// Refuses a namespace the worker does not allow.
    /// </summary>
    public static void EnsureNamespaceAllowed(string ns, KubernetesOptions options)
    {
        if (!DnsLabelRegex().IsMatch(ns ?? string.Empty))
            throw new PermanentJobException($"Namespace '{ns}' is not a valid namespace name.");

        var fallback = string.IsNullOrWhiteSpace(options.DefaultNamespace) ? "default" : options.DefaultNamespace.Trim();
        var allowed = options.AllowedNamespaces ?? [];

        if (ns == fallback || allowed.Any(a => a?.Trim() == "*" || string.Equals(a?.Trim(), ns, StringComparison.Ordinal)))
            return;

        throw new PermanentJobException($"Namespace '{ns}' is not allowed. Allowed: {string.Join(", ", new[] { fallback }.Concat(allowed))}.");
    }

    /// <summary>
    /// Refuses a kind KubectlApply may not apply.
    /// </summary>
    public static void EnsureKindAllowed(string kind, KubernetesOptions options)
    {
        var allowed = options.AllowedApplyKinds ?? [];

        if (allowed.Any(k => k?.Trim() == "*" || string.Equals(k?.Trim(), kind, StringComparison.Ordinal)))
            return;

        throw new PermanentJobException($"Kind '{kind}' may not be applied by this worker. Allowed: {string.Join(", ", allowed)} (ContainerWorker:Kubernetes:AllowedApplyKinds).");
    }

    /// <summary>
    /// Checks the documents of an apply, all before anything is applied, and returns where each goes.
    /// </summary>
    public static List<(ManifestTarget Target, JsonObject Manifest)> PlanApply(KubectlApplyJobData data, KubernetesOptions options)
    {
        if (data == null)
            throw new PermanentJobException("Job data is required.");

        var defaultNamespace = ResolveNamespace(data.Namespace, options);
        var documents = ParseDocuments(data.Manifest);
        var plan = new List<(ManifestTarget, JsonObject)>();

        foreach (var manifest in documents)
        {
            var target = Describe(manifest, defaultNamespace);

            EnsureKindAllowed(target.Kind, options);

            if (!DnsSubdomainRegex().IsMatch(target.Name))
                throw new PermanentJobException($"{target.Kind} name '{target.Name}' is not a valid object name.");

            if (target.Namespaced)
            {
                EnsureNamespaceAllowed(target.Namespace, options);

                // The object goes to the namespace in its manifest, or the default one; say so in the body too.
                ((JsonObject)manifest["metadata"]!)["namespace"] = target.Namespace;
            }

            plan.Add((target, manifest));
        }

        return plan;
    }

    #endregion

    #region Generated objects

    /// <summary>
    /// A Job name: the prefix (made a valid name, at most 30 characters), then part of the occurrence id and a random part.
    /// </summary>
    public static string GenerateJobName(string prefix, Guid occurrenceId, string randomSuffix = null)
    {
        var clean = new string((prefix ?? string.Empty).ToLowerInvariant().Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-').ToArray()).Trim('-');

        if (clean.Length > 30)
            clean = clean[..30].Trim('-');

        if (clean.Length == 0 || !char.IsAsciiLetterLower(clean[0]))
            clean = "milvaion" + (clean.Length > 0 ? "-" + clean : string.Empty);

        randomSuffix ??= Guid.NewGuid().ToString("N")[..5];

        return $"{clean}-{occurrenceId.ToString("N")[..8]}-{randomSuffix}";
    }

    /// <summary>
    /// The batch/v1 Job of a RunKubernetesJob: from image and command, or from the job data's raw manifest.
    /// </summary>
    /// <param name="data">Job data.</param>
    /// <param name="options">Kubernetes options.</param>
    /// <param name="name">Name of the Job.</param>
    /// <param name="ns">Namespace of the Job, already allowed.</param>
    /// <param name="occurrenceId">Occurrence the Job belongs to.</param>
    /// <param name="configMapName">Name of the ConfigMap of the input files, or null when there are none.</param>
    public static JsonObject BuildJob(RunKubernetesJobData data, KubernetesOptions options, string name, string ns, Guid occurrenceId, string configMapName)
    {
        var labels = BuildLabels(data.Labels, occurrenceId);

        if (data.BackoffLimit < 0)
            throw new PermanentJobException("BackoffLimit cannot be negative.");

        if (data.TimeoutSeconds < 0)
            throw new PermanentJobException("TimeoutSeconds cannot be negative.");

        JsonObject job;

        if (!string.IsNullOrWhiteSpace(data.Manifest))
        {
            job = FromRawManifest(data, options, ns);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(data.Image))
                throw new PermanentJobException("Set Image (with optional Command and Args), or a raw Manifest.");

            var container = new JsonObject
            {
                ["name"] = ContainerName,
                ["image"] = data.Image.Trim(),
            };

            if (data.Command is { Count: > 0 })
                container["command"] = ToArray(data.Command, "Command");

            if (data.Args is { Count: > 0 })
                container["args"] = ToArray(data.Args, "Args");

            if (data.Environment is { Count: > 0 })
            {
                var env = new JsonArray();

                foreach (var (key, value) in data.Environment)
                {
                    if (string.IsNullOrEmpty(key) || !EnvNameRegex().IsMatch(key))
                        throw new PermanentJobException($"Environment variable name '{key}' is invalid.");

                    env.Add(new JsonObject { ["name"] = key, ["value"] = value ?? string.Empty });
                }

                container["env"] = env;
            }

            var resources = BuildResources(data);

            if (resources != null)
                container["resources"] = resources;

            var podSpec = new JsonObject
            {
                ["restartPolicy"] = "Never",
                ["containers"] = new JsonArray(container),
            };

            var serviceAccount = ResolveServiceAccount(data.ServiceAccountName, options);

            if (serviceAccount != null)
                podSpec["serviceAccountName"] = serviceAccount;
            else
                podSpec["automountServiceAccountToken"] = false;

            if (data.ImagePullSecrets is { Count: > 0 })
            {
                var secrets = new JsonArray();

                foreach (var secret in data.ImagePullSecrets.Where(s => !string.IsNullOrWhiteSpace(s)))
                {
                    if (!DnsSubdomainRegex().IsMatch(secret.Trim()))
                        throw new PermanentJobException($"Image pull secret '{secret}' is not a valid name.");

                    secrets.Add(new JsonObject { ["name"] = secret.Trim() });
                }

                podSpec["imagePullSecrets"] = secrets;
            }

            if (configMapName != null)
            {
                var mountPath = string.IsNullOrWhiteSpace(options.InputFilesPath) ? "/milvaion/files" : options.InputFilesPath.TrimEnd('/');

                container["volumeMounts"] = new JsonArray(new JsonObject { ["name"] = InputFilesVolume, ["mountPath"] = mountPath, ["readOnly"] = true });
                podSpec["volumes"] = new JsonArray(new JsonObject { ["name"] = InputFilesVolume, ["configMap"] = new JsonObject { ["name"] = configMapName } });
            }

            job = new JsonObject
            {
                ["apiVersion"] = "batch/v1",
                ["kind"] = "Job",
                ["metadata"] = new JsonObject(),
                ["spec"] = new JsonObject
                {
                    ["backoffLimit"] = data.BackoffLimit,
                    ["template"] = new JsonObject
                    {
                        ["metadata"] = new JsonObject(),
                        ["spec"] = podSpec,
                    },
                },
            };
        }

        var metadata = (JsonObject)job["metadata"]!;
        metadata.Remove("generateName");
        metadata["name"] = name;
        metadata["namespace"] = ns;
        MergeLabels(metadata, labels);

        var spec = (JsonObject)job["spec"]!;
        var templateMetadata = spec["template"]!["metadata"] as JsonObject ?? new JsonObject();
        spec["template"]!["metadata"] = templateMetadata;
        MergeLabels(templateMetadata, labels);

        if (data.TimeoutSeconds > 0)
            spec["activeDeadlineSeconds"] = data.TimeoutSeconds;

        // A safety net: Kubernetes removes the Job even if the worker dies before deleting it.
        if (!spec.ContainsKey("ttlSecondsAfterFinished") && options.JobTtlSecondsAfterFinished > 0)
            spec["ttlSecondsAfterFinished"] = options.JobTtlSecondsAfterFinished;

        return job;
    }

    /// <summary>
    /// The ConfigMap holding a RunKubernetesJob's input files.
    /// </summary>
    public static JsonObject BuildInputFilesConfigMap(IReadOnlyDictionary<string, string> files, string name, string ns, Guid occurrenceId)
    {
        var data = new JsonObject();
        long size = 0;

        foreach (var (key, content) in files)
        {
            var fileName = key?.Trim();

            if (string.IsNullOrEmpty(fileName) || fileName.Length > 253 || !ConfigMapKeyRegex().IsMatch(fileName) || fileName.StartsWith('.'))
                throw new PermanentJobException($"Input file '{key}' has an invalid name. Use letters, digits, '.', '-' and '_' (no folders, not starting with a dot).");

            if (data.ContainsKey(fileName))
                throw new PermanentJobException($"Input file '{fileName}' is given twice.");

            size += fileName.Length + System.Text.Encoding.UTF8.GetByteCount(content ?? string.Empty);
            data[fileName] = content ?? string.Empty;
        }

        if (size > _maxConfigMapBytes)
            throw new PermanentJobException($"Input files take {size} bytes; a ConfigMap holds at most about 1 MB.");

        var metadata = new JsonObject { ["name"] = name, ["namespace"] = ns };
        MergeLabels(metadata, BuildLabels(null, occurrenceId));

        return new JsonObject
        {
            ["apiVersion"] = "v1",
            ["kind"] = "ConfigMap",
            ["metadata"] = metadata,
            ["data"] = data,
        };
    }

    /// <summary>
    /// The strategic merge patch <c>kubectl rollout restart</c> sends.
    /// </summary>
    public static string BuildRestartPatch(DateTimeOffset restartedAt) => new JsonObject
    {
        ["spec"] = new JsonObject
        {
            ["template"] = new JsonObject
            {
                ["metadata"] = new JsonObject
                {
                    ["annotations"] = new JsonObject
                    {
                        [RestartedAtAnnotation] = restartedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                    },
                },
            },
        },
    }.ToJsonString();

    /// <summary>
    /// Checks a resource quantity such as <c>250m</c>, <c>1</c> or <c>512Mi</c>.
    /// </summary>
    public static bool IsValidQuantity(string quantity) => !string.IsNullOrWhiteSpace(quantity) && QuantityRegex().IsMatch(quantity.Trim());

    /// <summary>
    /// Checks a workload or object name.
    /// </summary>
    public static bool IsValidName(string name) => !string.IsNullOrWhiteSpace(name) && DnsSubdomainRegex().IsMatch(name);

    private static JsonObject FromRawManifest(RunKubernetesJobData data, KubernetesOptions options, string ns)
    {
        if (!options.AllowRawJobManifest)
            throw new PermanentJobException("This worker does not allow raw Job manifests (ContainerWorker:Kubernetes:AllowRawJobManifest is off). Use Image and Command.");

        if (!string.IsNullOrWhiteSpace(data.Image) || data.Command is { Count: > 0 } || data.Args is { Count: > 0 } || data.Environment is { Count: > 0 } || data.InputFiles is { Count: > 0 })
            throw new PermanentJobException("With a raw Manifest, leave Image, Command, Args, Environment and InputFiles empty; put them in the manifest.");

        var documents = ParseDocuments(data.Manifest);

        if (documents.Count != 1)
            throw new PermanentJobException("The Manifest must hold exactly one Job.");

        var job = documents[0];

        if (job["apiVersion"]?.ToString() != "batch/v1" || job["kind"]?.ToString() != "Job")
            throw new PermanentJobException("The Manifest must be a batch/v1 Job.");

        if (job["metadata"] is not JsonObject metadata)
            job["metadata"] = metadata = new JsonObject();

        var manifestNamespace = metadata["namespace"]?.GetValueKind() == JsonValueKind.String ? metadata["namespace"]!.GetValue<string>() : null;

        if (!string.IsNullOrWhiteSpace(manifestNamespace) && manifestNamespace != ns)
            throw new PermanentJobException($"The Manifest's namespace '{manifestNamespace}' differs from the job's namespace '{ns}'. Set Namespace in the job data instead.");

        if (job["spec"]?["template"]?["spec"] is not JsonObject podSpec)
            throw new PermanentJobException("The Manifest has no spec.template.spec.");

        if (podSpec["containers"] is not JsonArray { Count: > 0 })
            throw new PermanentJobException("The Manifest's pod has no containers.");

        if (!podSpec.ContainsKey("restartPolicy"))
            podSpec["restartPolicy"] = "Never";

        if (podSpec["serviceAccountName"]?.GetValueKind() == JsonValueKind.String || podSpec["serviceAccount"]?.GetValueKind() == JsonValueKind.String)
        {
            var account = (podSpec["serviceAccountName"] ?? podSpec["serviceAccount"])!.GetValue<string>();
            ResolveServiceAccount(account, options);
        }

        return job;
    }

    private static string ResolveServiceAccount(string requested, KubernetesOptions options)
    {
        if (string.IsNullOrWhiteSpace(requested))
            return null;

        var account = requested.Trim();
        var allowed = options.AllowedServiceAccounts ?? [];

        if (!allowed.Any(a => string.Equals(a?.Trim(), account, StringComparison.Ordinal)))
            throw new PermanentJobException($"Service account '{account}' is not allowed (ContainerWorker:Kubernetes:AllowedServiceAccounts).");

        return account;
    }

    private static JsonObject BuildResources(RunKubernetesJobData data)
    {
        JsonObject requests = null, limits = null;

        void Add(ref JsonObject target, string key, string value, string field)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;

            if (!IsValidQuantity(value))
                throw new PermanentJobException($"{field} '{value}' is not a Kubernetes quantity such as 250m, 1 or 512Mi.");

            target ??= new JsonObject();
            target[key] = value.Trim();
        }

        Add(ref requests, "cpu", data.CpuRequest, nameof(data.CpuRequest));
        Add(ref requests, "memory", data.MemoryRequest, nameof(data.MemoryRequest));
        Add(ref limits, "cpu", data.CpuLimit, nameof(data.CpuLimit));
        Add(ref limits, "memory", data.MemoryLimit, nameof(data.MemoryLimit));

        if (requests == null && limits == null)
            return null;

        var resources = new JsonObject();

        if (requests != null)
            resources["requests"] = requests;

        if (limits != null)
            resources["limits"] = limits;

        return resources;
    }

    private static Dictionary<string, string> BuildLabels(Dictionary<string, string> custom, Guid occurrenceId)
    {
        var labels = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (key, value) in custom ?? [])
        {
            if (string.IsNullOrEmpty(key) || key.Length > 316 || !LabelKeyRegex().IsMatch(key))
                throw new PermanentJobException($"Label key '{key}' is not valid.");

            if (!LabelValueRegex().IsMatch(value ?? string.Empty))
                throw new PermanentJobException($"Label '{key}' has an invalid value: at most 63 letters, digits, '-', '_' or '.', starting and ending with a letter or digit.");

            labels[key] = value ?? string.Empty;
        }

        labels[ManagedByLabel] = "milvaion";
        labels[OccurrenceLabel] = occurrenceId.ToString("N");

        return labels;
    }

    private static void MergeLabels(JsonObject metadata, Dictionary<string, string> labels)
    {
        if (metadata["labels"] is not JsonObject existing)
            metadata["labels"] = existing = new JsonObject();

        foreach (var (key, value) in labels)
            existing[key] = value;
    }

    private static JsonArray ToArray(List<string> items, string field)
    {
        if (items.Any(i => i == null))
            throw new PermanentJobException($"{field} items cannot be null.");

        return new JsonArray([.. items.Select(i => (JsonNode)JsonValue.Create(i))]);
    }

    #endregion
}
