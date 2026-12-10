using ContainerWorker.Jobs;
using ContainerWorker.Options;
using ContainerWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ContainerWorkerTests;

[Trait("Worker Unit Tests", "ContainerWorker Kubernetes manifests, policies and rollout status.")]
public class KubernetesManifestsTests
{
    private static readonly Guid _occurrence = Guid.Parse("0123456789abcdef0123456789abcdef");

    private static KubernetesOptions Options(Action<KubernetesOptions> configure = null)
    {
        var options = new KubernetesOptions { Enabled = true, DefaultNamespace = "jobs", AllowedNamespaces = ["batch"] };
        configure?.Invoke(options);

        return options;
    }

    #region YAML

    [Fact]
    public void ParseDocuments_ShouldSplitDocumentsAndTypeScalarsLikeYaml12()
    {
        var documents = KubernetesManifests.ParseDocuments("""
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: web
            spec:
              replicas: 3
              paused: false
              ratio: 0.5
              nothing: ~
              quoted: "3"
              version: '1.0'
              tag: v1
              block: |
                line one
                line two
            ---
            ---
            apiVersion: v1
            kind: ConfigMap
            metadata: { name: cfg }
            data:
              enabled: "true"
            """);

        documents.Should().HaveCount(2);

        var spec = documents[0]["spec"]!.AsObject();
        spec["replicas"]!.GetValueKind().Should().Be(JsonValueKind.Number);
        spec["replicas"]!.GetValue<long>().Should().Be(3);
        spec["paused"]!.GetValue<bool>().Should().BeFalse();
        spec["ratio"]!.GetValue<double>().Should().Be(0.5);
        spec["nothing"].Should().BeNull();
        spec["quoted"]!.GetValue<string>().Should().Be("3");
        spec["version"]!.GetValue<string>().Should().Be("1.0");
        spec["tag"]!.GetValue<string>().Should().Be("v1");
        spec["block"]!.GetValue<string>().Should().Be("line one\nline two\n");

        documents[1]["data"]!["enabled"]!.GetValue<string>().Should().Be("true");
    }

    [Fact]
    public void ParseDocuments_ShouldAcceptJson()
    {
        var documents = KubernetesManifests.ParseDocuments("""{"apiVersion":"v1","kind":"ConfigMap","metadata":{"name":"x"},"data":{"a":"1"}}""");

        documents.Should().ContainSingle();
        documents[0]["data"]!["a"]!.GetValue<string>().Should().Be("1");
    }

    [Theory]
    [InlineData("")]
    [InlineData("---\n---\n")]
    [InlineData("- a\n- b")]
    [InlineData("key: [unclosed")]
    [InlineData("a: 1\na: 2")]
    public void ParseDocuments_ShouldRejectInvalidManifests(string text)
    {
        var act = () => KubernetesManifests.ParseDocuments(text);

        act.Should().Throw<PermanentJobException>();
    }

    #endregion

    #region Apply

    [Theory]
    [InlineData("v1", "ConfigMap", "", "v1", "configmaps", true)]
    [InlineData("apps/v1", "Deployment", "apps", "v1", "deployments", true)]
    [InlineData("networking.k8s.io/v1", "Ingress", "networking.k8s.io", "v1", "ingresses", true)]
    [InlineData("networking.k8s.io/v1", "NetworkPolicy", "networking.k8s.io", "v1", "networkpolicies", true)]
    [InlineData("v1", "Namespace", "", "v1", "namespaces", false)]
    [InlineData("rbac.authorization.k8s.io/v1", "ClusterRole", "rbac.authorization.k8s.io", "v1", "clusterroles", false)]
    [InlineData("example.com/v1", "Widget", "example.com", "v1", "widgets", true)]
    public void Describe_ShouldFindTheResourceOfAManifest(string apiVersion, string kind, string group, string version, string plural, bool namespaced)
    {
        var manifest = new JsonObject { ["apiVersion"] = apiVersion, ["kind"] = kind, ["metadata"] = new JsonObject { ["name"] = "x" } };

        var target = KubernetesManifests.Describe(manifest, "jobs");

        target.Group.Should().Be(group);
        target.Version.Should().Be(version);
        target.Plural.Should().Be(plural);
        target.Namespaced.Should().Be(namespaced);
        target.Namespace.Should().Be(namespaced ? "jobs" : null);
    }

    [Theory]
    [InlineData("Policy", "policies")]
    [InlineData("Gateway", "gateways")]
    [InlineData("Status", "statuses")]
    [InlineData("Endpoints", "endpoints")]
    [InlineData("StorageClass", "storageclasses")]
    public void PluralOf_ShouldFollowKubernetesPlurals(string kind, string plural) => KubernetesManifests.PluralOf(kind).Should().Be(plural);

    [Fact]
    public void PlanApply_ShouldCheckEveryDocumentBeforeApplying()
    {
        var data = new KubectlApplyJobData
        {
            Manifest = """
                apiVersion: v1
                kind: ConfigMap
                metadata: { name: cfg }
                ---
                apiVersion: rbac.authorization.k8s.io/v1
                kind: ClusterRoleBinding
                metadata: { name: escalate }
                """,
        };

        var act = () => KubernetesManifests.PlanApply(data, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*ClusterRoleBinding*");
    }

    [Fact]
    public void PlanApply_ShouldPutObjectsInTheirNamespaceOrTheDefault()
    {
        var data = new KubectlApplyJobData
        {
            Namespace = "batch",
            Manifest = """
                apiVersion: v1
                kind: ConfigMap
                metadata: { name: a }
                ---
                apiVersion: apps/v1
                kind: Deployment
                metadata: { name: b, namespace: jobs }
                """,
        };

        var plan = KubernetesManifests.PlanApply(data, Options());

        plan.Select(p => p.Target.Namespace).Should().Equal("batch", "jobs");
        plan[0].Manifest["metadata"]!["namespace"]!.GetValue<string>().Should().Be("batch");
    }

    [Fact]
    public void PlanApply_ShouldRefuseNamespacesTheWorkerDoesNotAllow()
    {
        var data = new KubectlApplyJobData { Manifest = "apiVersion: v1\nkind: ConfigMap\nmetadata: { name: a, namespace: kube-system }" };

        var act = () => KubernetesManifests.PlanApply(data, Options());

        act.Should().Throw<PermanentJobException>().WithMessage("*kube-system*");
    }

    [Fact]
    public void PlanApply_ShouldAllowEveryKindAndNamespaceWithWildcards()
    {
        var data = new KubectlApplyJobData { Manifest = "apiVersion: v1\nkind: ConfigMap\nmetadata: { name: a, namespace: anywhere }" };

        var plan = KubernetesManifests.PlanApply(data, Options(o => { o.AllowedNamespaces = ["*"]; o.AllowedApplyKinds = ["*"]; }));

        plan.Should().ContainSingle();
    }

    [Theory]
    [InlineData("apiVersion: v1\nkind: ConfigMap\nmetadata: { generateName: x- }")]
    [InlineData("kind: ConfigMap\nmetadata: { name: a }")]
    [InlineData("apiVersion: v1\nkind: List\nitems: []\nmetadata: { name: a }")]
    [InlineData("apiVersion: v1\nkind: ConfigMap\nmetadata: { name: Bad_Name }")]
    public void PlanApply_ShouldRejectIncompleteManifests(string manifest)
    {
        var act = () => KubernetesManifests.PlanApply(new KubectlApplyJobData { Manifest = manifest }, Options(o => o.AllowedApplyKinds = ["*"]));

        act.Should().Throw<PermanentJobException>();
    }

    #endregion

    #region Jobs

    [Fact]
    public void GenerateJobName_ShouldMakeAValidShortName()
    {
        KubernetesManifests.GenerateJobName("Nightly_Export!", _occurrence, "abcde").Should().Be("nightly-export-01234567-abcde");
        KubernetesManifests.GenerateJobName("", _occurrence, "abcde").Should().Be("milvaion-01234567-abcde");
        KubernetesManifests.GenerateJobName("9lives", _occurrence, "abcde").Should().Be("milvaion-9lives-01234567-abcde");
        KubernetesManifests.GenerateJobName(new string('a', 80), _occurrence).Length.Should().BeLessThanOrEqualTo(52);
    }

    [Fact]
    public void BuildJob_ShouldGenerateAJobFromImageAndCommand()
    {
        var data = new RunKubernetesJobData
        {
            Image = "busybox:1.37",
            Command = ["sh", "-c"],
            Args = ["echo hi"],
            Environment = new() { ["MODE"] = "full" },
            CpuRequest = "100m",
            MemoryLimit = "256Mi",
            ImagePullSecrets = ["regcred"],
            Labels = new() { ["team"] = "data" },
            BackoffLimit = 2,
            TimeoutSeconds = 300,
        };

        var job = KubernetesManifests.BuildJob(data, Options(), "export-1", "jobs", _occurrence, "export-1-files");

        job["apiVersion"]!.GetValue<string>().Should().Be("batch/v1");
        job["kind"]!.GetValue<string>().Should().Be("Job");
        job["metadata"]!["name"]!.GetValue<string>().Should().Be("export-1");
        job["metadata"]!["namespace"]!.GetValue<string>().Should().Be("jobs");
        job["metadata"]!["labels"]![KubernetesManifests.ManagedByLabel]!.GetValue<string>().Should().Be("milvaion");
        job["metadata"]!["labels"]!["team"]!.GetValue<string>().Should().Be("data");

        var spec = job["spec"]!;
        spec["backoffLimit"]!.GetValue<int>().Should().Be(2);
        spec["activeDeadlineSeconds"]!.GetValue<int>().Should().Be(300);
        spec["ttlSecondsAfterFinished"]!.GetValue<int>().Should().Be(600);
        spec["template"]!["metadata"]!["labels"]![KubernetesManifests.OccurrenceLabel]!.GetValue<string>().Should().Be(_occurrence.ToString("N"));

        var pod = spec["template"]!["spec"]!;
        pod["restartPolicy"]!.GetValue<string>().Should().Be("Never");
        pod["automountServiceAccountToken"]!.GetValue<bool>().Should().BeFalse();
        pod["imagePullSecrets"]![0]!["name"]!.GetValue<string>().Should().Be("regcred");
        pod["volumes"]![0]!["configMap"]!["name"]!.GetValue<string>().Should().Be("export-1-files");

        var container = pod["containers"]![0]!;
        container["name"]!.GetValue<string>().Should().Be("main");
        container["image"]!.GetValue<string>().Should().Be("busybox:1.37");
        container["command"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("sh", "-c");
        container["args"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("echo hi");
        container["env"]![0]!["name"]!.GetValue<string>().Should().Be("MODE");
        container["resources"]!["requests"]!["cpu"]!.GetValue<string>().Should().Be("100m");
        container["resources"]!["limits"]!["memory"]!.GetValue<string>().Should().Be("256Mi");
        container["volumeMounts"]![0]!["mountPath"]!.GetValue<string>().Should().Be("/milvaion/files");
    }

    [Theory]
    [InlineData("lots", null)]
    [InlineData(null, "1 GB")]
    public void BuildJob_ShouldRejectInvalidQuantities(string cpu, string memory)
    {
        var act = () => KubernetesManifests.BuildJob(new RunKubernetesJobData { Image = "busybox", CpuLimit = cpu, MemoryRequest = memory }, Options(), "x", "jobs", _occurrence, null);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void BuildJob_ShouldOnlyAcceptAllowedServiceAccounts()
    {
        var data = new RunKubernetesJobData { Image = "busybox", ServiceAccountName = "deployer" };

        var act = () => KubernetesManifests.BuildJob(data, Options(), "x", "jobs", _occurrence, null);
        act.Should().Throw<PermanentJobException>().WithMessage("*deployer*");

        var job = KubernetesManifests.BuildJob(data, Options(o => o.AllowedServiceAccounts = ["deployer"]), "x", "jobs", _occurrence, null);
        job["spec"]!["template"]!["spec"]!["serviceAccountName"]!.GetValue<string>().Should().Be("deployer");
    }

    [Fact]
    public void BuildJob_ShouldRefuseRawManifestsUnlessAllowed()
    {
        var data = new RunKubernetesJobData { Manifest = RawJob() };

        var act = () => KubernetesManifests.BuildJob(data, Options(), "x", "jobs", _occurrence, null);

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowRawJobManifest*");
    }

    [Fact]
    public void BuildJob_ShouldTakeARawManifestWithAGeneratedNameAndLabels()
    {
        var job = KubernetesManifests.BuildJob(new RunKubernetesJobData { Manifest = RawJob() }, Options(o => o.AllowRawJobManifest = true), "gen-1", "jobs", _occurrence, null);

        job["metadata"]!["name"]!.GetValue<string>().Should().Be("gen-1");
        job["metadata"]!.AsObject().ContainsKey("generateName").Should().BeFalse();
        job["metadata"]!["labels"]!["app"]!.GetValue<string>().Should().Be("report");
        job["metadata"]!["labels"]![KubernetesManifests.ManagedByLabel]!.GetValue<string>().Should().Be("milvaion");
        job["spec"]!["template"]!["spec"]!["restartPolicy"]!.GetValue<string>().Should().Be("OnFailure");
        job["spec"]!["template"]!["spec"]!["containers"]![0]!["name"]!.GetValue<string>().Should().Be("report");
    }

    [Theory]
    [InlineData("apiVersion: v1\nkind: Pod\nmetadata: { name: p }\nspec: { containers: [ { name: a, image: b } ] }")]
    [InlineData("apiVersion: batch/v1\nkind: Job\nmetadata: { name: j, namespace: other }\nspec: { template: { spec: { containers: [ { name: a, image: b } ] } } }")]
    [InlineData("apiVersion: batch/v1\nkind: Job\nmetadata: { name: j }\nspec: { template: { spec: { containers: [] } } }")]
    [InlineData("apiVersion: batch/v1\nkind: Job\nmetadata: { name: j }\nspec: { template: { spec: { serviceAccountName: admin, containers: [ { name: a, image: b } ] } } }")]
    public void BuildJob_ShouldRejectRawManifestsThatAreNotAPlainJobHere(string manifest)
    {
        var act = () => KubernetesManifests.BuildJob(new RunKubernetesJobData { Manifest = manifest }, Options(o => o.AllowRawJobManifest = true), "x", "jobs", _occurrence, null);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void BuildJob_ShouldRefuseImageFieldsNextToARawManifest()
    {
        var act = () => KubernetesManifests.BuildJob(new RunKubernetesJobData { Manifest = RawJob(), Image = "busybox" }, Options(o => o.AllowRawJobManifest = true), "x", "jobs", _occurrence, null);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void BuildInputFilesConfigMap_ShouldHoldTheFiles()
    {
        var configMap = KubernetesManifests.BuildInputFilesConfigMap(new Dictionary<string, string> { ["query.sql"] = "select 1", ["config.json"] = "{}" }, "x-files", "jobs", _occurrence);

        configMap["kind"]!.GetValue<string>().Should().Be("ConfigMap");
        configMap["metadata"]!["name"]!.GetValue<string>().Should().Be("x-files");
        configMap["data"]!["query.sql"]!.GetValue<string>().Should().Be("select 1");
    }

    [Theory]
    [InlineData("dir/file.txt")]
    [InlineData(".hidden")]
    [InlineData("a b")]
    public void BuildInputFilesConfigMap_ShouldRejectNamesAConfigMapCannotHold(string name)
    {
        var act = () => KubernetesManifests.BuildInputFilesConfigMap(new Dictionary<string, string> { [name] = "x" }, "x-files", "jobs", _occurrence);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ResolveNamespace_ShouldDefaultAndEnforceTheAllowList()
    {
        KubernetesManifests.ResolveNamespace(null, Options()).Should().Be("jobs");
        KubernetesManifests.ResolveNamespace("batch", Options()).Should().Be("batch");

        var act = () => KubernetesManifests.ResolveNamespace("kube-system", Options());
        act.Should().Throw<PermanentJobException>();

        act = () => KubernetesManifests.ResolveNamespace("Not_Valid", Options(o => o.AllowedNamespaces = ["*"]));
        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void BuildRestartPatch_ShouldSetTheRestartedAtAnnotation()
    {
        var patch = KubernetesManifests.BuildRestartPatch(new DateTimeOffset(2026, 12, 10, 8, 30, 0, TimeSpan.FromHours(3)));

        patch.Should().Be("""{"spec":{"template":{"metadata":{"annotations":{"kubectl.kubernetes.io/restartedAt":"2026-12-10T05:30:00Z"}}}}}""");
    }

    [Theory]
    [InlineData("250m", true)]
    [InlineData("1", true)]
    [InlineData("0.5", true)]
    [InlineData("512Mi", true)]
    [InlineData("1e3", true)]
    [InlineData("1 Gi", false)]
    [InlineData("-1", false)]
    [InlineData("abc", false)]
    public void IsValidQuantity_ShouldFollowKubernetesQuantities(string quantity, bool valid) => KubernetesManifests.IsValidQuantity(quantity).Should().Be(valid);

    private static string RawJob() => """
        apiVersion: batch/v1
        kind: Job
        metadata:
          generateName: report-
          labels: { app: report }
        spec:
          template:
            spec:
              restartPolicy: OnFailure
              containers:
                - name: report
                  image: busybox
                  command: [echo, hi]
        """;

    #endregion

    #region Rollout status

    [Fact]
    public void Deployment_ShouldWaitForEachStageOfTheRollout()
    {
        RolloutStatus.Deployment(2, 1, 3, 3, 3, 3, false).Done.Should().BeFalse("the new generation is not observed yet");
        RolloutStatus.Deployment(2, 2, 3, 1, 4, 3, false).Message.Should().Contain("1 out of 3 new replicas");
        RolloutStatus.Deployment(2, 2, 3, 3, 4, 3, false).Message.Should().Contain("1 old replicas are pending termination");
        RolloutStatus.Deployment(2, 2, 3, 3, 3, 2, false).Message.Should().Contain("2 of 3 updated replicas are available");
        RolloutStatus.Deployment(2, 2, 3, 3, 3, 3, false).Done.Should().BeTrue();
        RolloutStatus.Deployment(2, 2, 3, 1, 3, 1, true).Failed.Should().BeTrue();
    }

    [Fact]
    public void StatefulSet_ShouldWaitForReadyPodsAndTheNewRevision()
    {
        RolloutStatus.StatefulSet(3, 3, 3, null, 2, 3, "rev-a", "rev-b").Message.Should().Contain("1 pods to be ready");
        RolloutStatus.StatefulSet(3, 3, 3, null, 3, 2, "rev-a", "rev-b").Done.Should().BeFalse();
        RolloutStatus.StatefulSet(3, 3, 3, null, 3, 3, "rev-b", "rev-b").Done.Should().BeTrue();
        RolloutStatus.StatefulSet(3, 3, 3, 2, 3, 1, "rev-a", "rev-b").Done.Should().BeTrue("a partition of 2 only updates one pod");
    }

    [Fact]
    public void DaemonSet_ShouldWaitForUpdatedAndAvailablePods()
    {
        RolloutStatus.DaemonSet(5, 5, 4, 2, 4).Message.Should().Contain("2 out of 4 new pods");
        RolloutStatus.DaemonSet(5, 5, 4, 4, 3).Message.Should().Contain("3 of 4 updated pods are available");
        RolloutStatus.DaemonSet(5, 5, 4, 4, 4).Done.Should().BeTrue();
    }

    #endregion
}
