using ContainerWorker.Jobs;
using ContainerWorker.Options;
using ContainerWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Formats.Tar;

namespace Milvaion.UnitTests.ContainerWorkerTests;

[Trait("Worker Unit Tests", "ContainerWorker RunContainer planning and option validation.")]
public class ContainerRunPlannerTests
{
    [Fact]
    public void Plan_ShouldBuildTheRunFromJobData()
    {
        var spec = ContainerRunPlanner.Plan(new RunContainerJobData
        {
            Image = "alpine",
            Command = ["sh", "-c", "echo $GREETING"],
            Environment = new() { ["GREETING"] = "hello", ["EMPTY"] = null },
            InputFiles = new() { ["conf/app.json"] = "{}" },
            WorkingDirectory = "/data",
            User = "1000:1000",
            CpuLimit = 0.25,
            MemoryLimit = "128m",
            SuccessExitCodes = [0, 3],
            OutputsFile = "/milvaion/outputs.json",
        }, new DockerOptions());

        spec.Image.Should().Be("alpine:latest");
        spec.Entrypoint.Should().BeNull();
        spec.Command.Should().Equal("sh", "-c", "echo $GREETING");
        spec.Environment.Should().Equal("GREETING=hello", "EMPTY=");
        spec.InputFiles.Should().ContainKey("conf/app.json");
        spec.InputFilesPath.Should().Be("/milvaion/files");
        spec.WorkingDirectory.Should().Be("/data");
        spec.User.Should().Be("1000:1000");
        spec.NetworkMode.Should().Be("bridge");
        spec.NanoCpus.Should().Be(250_000_000);
        spec.MemoryBytes.Should().Be(128L * 1024 * 1024);
        spec.PidsLimit.Should().Be(1024);
        spec.NoNewPrivileges.Should().BeTrue();
        spec.SuccessExitCodes.Should().BeEquivalentTo([0L, 3L]);
        spec.OutputsFile.Should().Be("/milvaion/outputs.json");
    }

    [Fact]
    public void Plan_ShouldRefuseWhenDockerIsTurnedOff()
    {
        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine" }, new DockerOptions { Enabled = false });

        act.Should().Throw<PermanentJobException>().WithMessage("*Enabled*");
    }

    [Fact]
    public void Plan_ShouldEnforceAllowedImagePrefixes()
    {
        var options = new DockerOptions { AllowedImagePrefixes = ["registry.example.com/jobs/"] };

        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "registry.example.com.evil.io/jobs/x" }, options);
        act.Should().Throw<PermanentJobException>();

        ContainerRunPlanner.Plan(new RunContainerJobData { Image = "registry.example.com/jobs/export:1.4" }, options).Image.Should().Be("registry.example.com/jobs/export:1.4");
    }

    [Theory]
    [InlineData("host")]
    [InlineData("container:abc")]
    [InlineData("other-net")]
    public void Plan_ShouldRefuseNetworksTheWorkerDoesNotAllow(string network)
    {
        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", Network = network }, new DockerOptions());

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Plan_ShouldJoinAnAllowedNetworkOrNone()
    {
        var options = new DockerOptions { AllowedNetworks = ["backend"] };

        ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", Network = "backend" }, options).NetworkMode.Should().Be("backend");
        ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", NetworkEnabled = false }, options).NetworkMode.Should().Be("none");
        ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine" }, new DockerOptions { AllowNetwork = false }).NetworkMode.Should().Be("none");
    }

    [Fact]
    public void ParseMounts_ShouldRefuseMountsUnlessAllowed()
    {
        var act = () => ContainerRunPlanner.ParseMounts(["/srv/data:/data"], new DockerOptions());

        act.Should().Throw<PermanentJobException>().WithMessage("*AllowHostMounts*");
    }

    [Theory]
    [InlineData("/srv/jobs/in:/in", "/srv/jobs/in", "/in", false)]
    [InlineData("/srv/jobs:/data:ro", "/srv/jobs", "/data", true)]
    [InlineData("/srv/jobs//x/:/data:rw", "/srv/jobs/x", "/data", false)]
    public void ParseMounts_ShouldAcceptMountsBelowAllowedPaths(string volume, string host, string container, bool readOnly)
    {
        var mounts = ContainerRunPlanner.ParseMounts([volume], new DockerOptions { AllowHostMounts = true, AllowedHostPaths = ["/srv/jobs"] });

        mounts.Should().ContainSingle().Which.Should().Be(new BindMount(host, container, readOnly));
    }

    [Theory]
    [InlineData("/var/run/docker.sock:/var/run/docker.sock")]
    [InlineData("/srv/jobs/../../etc:/etc2")]
    [InlineData("/srv/jobsX:/x")]
    [InlineData("relative:/x")]
    [InlineData("/srv/jobs:relative")]
    [InlineData("/srv/jobs:/x:rx")]
    [InlineData("/srv/jobs")]
    public void ParseMounts_ShouldRejectMountsOutsideAllowedPaths(string volume)
    {
        var act = () => ContainerRunPlanner.ParseMounts([volume], new DockerOptions { AllowHostMounts = true, AllowedHostPaths = ["/srv/jobs"] });

        act.Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("root; rm")]
    [InlineData("a b")]
    public void Plan_ShouldRejectInvalidUsers(string user)
    {
        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", User = user }, new DockerOptions());

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Plan_ShouldRefuseCustomUsersWhenTurnedOff()
    {
        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", User = "0" }, new DockerOptions { AllowCustomUser = false });

        act.Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData("../x")]
    [InlineData(".env")]
    [InlineData("/abs")]
    public void Plan_ShouldRejectUnsafeInputFilePaths(string path)
    {
        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", InputFiles = new() { [path] = "x" } }, new DockerOptions());

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Plan_ShouldCapLimitsAtTheWorkerBounds()
    {
        var options = new DockerOptions { MaxCpuLimit = 2, MaxMemoryLimit = "1g" };

        var spec = ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine" }, options);
        spec.NanoCpus.Should().Be(2_000_000_000, "with a bound and no limit, the bound is the limit");
        spec.MemoryBytes.Should().Be(1024L * 1024 * 1024);

        var act = () => ContainerRunPlanner.Plan(new RunContainerJobData { Image = "alpine", MemoryLimit = "2g" }, options);
        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public async Task BuildInputArchive_ShouldPlaceFilesUnderTheInputFolder()
    {
        using var archive = ContainerRunPlanner.BuildInputArchive("/milvaion/files", new Dictionary<string, string> { ["conf/app.json"] = "{}", ["a.txt"] = "A" });
        await using var reader = new TarReader(archive);
        var names = new List<string>();

        while (await reader.GetNextEntryAsync() is { } entry)
            names.Add(entry.Name);

        names.Should().Equal("milvaion/", "milvaion/files/", "milvaion/files/conf/", "milvaion/files/conf/app.json", "milvaion/files/a.txt");
    }

    [Fact]
    public void Validate_ShouldAcceptTheDefaults()
    {
        var options = new ContainerWorkerOptions();
        options.Kubernetes.Enabled = true;

        ContainerOptionsValidator.Validate(options).Should().BeEmpty();
    }

    [Fact]
    public void Validate_ShouldReportBrokenOptions()
    {
        var options = new ContainerWorkerOptions
        {
            Docker = new DockerOptions { AllowHostMounts = true, AllowedNetworks = ["host"], DefaultMemoryLimit = "huge", Endpoint = "::" },
            Kubernetes = new KubernetesOptions { Enabled = true, DefaultNamespace = "Bad_NS", PollIntervalSeconds = 0, FieldManager = "" },
        };

        var errors = ContainerOptionsValidator.Validate(options);

        errors.Should().Contain(e => e.Contains("AllowedHostPaths is empty"));
        errors.Should().Contain(e => e.Contains("'host'"));
        errors.Should().Contain(e => e.Contains("DefaultMemoryLimit"));
        errors.Should().Contain(e => e.Contains("Endpoint"));
        errors.Should().Contain(e => e.Contains("DefaultNamespace"));
        errors.Should().Contain(e => e.Contains("PollIntervalSeconds"));
        errors.Should().Contain(e => e.Contains("FieldManager"));
    }

    [Fact]
    public void Validate_ShouldRefuseTheRootFolderAsAnAllowedHostPath()
    {
        var options = new ContainerWorkerOptions { Docker = new DockerOptions { AllowHostMounts = true, AllowedHostPaths = ["/"] } };

        ContainerOptionsValidator.Validate(options).Should().Contain(e => e.Contains("AllowedHostPaths"));
    }

    [Fact]
    public void ContainerOutputs_ShouldTakeMarkerLines()
    {
        var outputs = new ContainerOutputs(1024);

        outputs.TryCaptureLine("::milvaion-output::{\"id\": \"42\"}").Status.Should().Be(OutputCaptureStatus.Captured);
        outputs.TryCaptureLine("ordinary").Status.Should().Be(OutputCaptureStatus.NotOutput);
        outputs.Values["id"].GetString().Should().Be("42");
    }
}
