using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using ScriptWorker.Jobs;
using ScriptWorker.Options;
using ScriptWorker.Services;

namespace Milvaion.UnitTests.ScriptWorkerTests;

[Trait("Worker Unit Tests", "ScriptWorker runner settings and option validation.")]
public class ScriptRunSettingsTests
{
    [Fact]
    public void ResolveDocker_ShouldUseTheLanguageImageAndWorkerDefaults()
    {
        var settings = ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Node, Code = "x" }, new ScriptWorkerOptions(), hasDependencies: false);

        settings.Image.Should().Be("node:24-slim");
        settings.NetworkMode.Should().Be("bridge");
        settings.NanoCpus.Should().Be(1_000_000_000);
        settings.MemoryBytes.Should().Be(512L * 1024 * 1024);
        settings.PidsLimit.Should().Be(512);
        settings.DropCapabilities.Should().BeTrue();
        settings.NoNewPrivileges.Should().BeTrue();
        settings.PullPolicy.Should().Be(ImagePullPolicy.IfNotPresent);
    }

    [Fact]
    public void ResolveDocker_ShouldRefuseCustomImagesUnlessAllowed()
    {
        var data = new ScriptJobData { Language = ScriptLanguage.Python, Code = "x", Image = "evil/miner" };

        var act = () => ScriptRunSettings.ResolveDocker(data, new ScriptWorkerOptions(), false);
        act.Should().Throw<PermanentJobException>().WithMessage("*AllowCustomImages*");

        var options = new ScriptWorkerOptions { Docker = new DockerRunnerOptions { AllowCustomImages = true, AllowedImagePrefixes = ["registry.example.com/"] } };

        act = () => ScriptRunSettings.ResolveDocker(data, options, false);
        act.Should().Throw<PermanentJobException>().WithMessage("*not allowed*");

        data.Image = "registry.example.com/python-ml";
        ScriptRunSettings.ResolveDocker(data, options, false).Image.Should().Be("registry.example.com/python-ml:latest");
    }

    [Fact]
    public void ResolveDocker_ShouldTurnOffNetworkWhenAskedOrWhenTheWorkerForbidsIt()
    {
        var off = ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Sh, Code = "x", NetworkEnabled = false }, new ScriptWorkerOptions(), false);
        off.NetworkMode.Should().Be("none");

        var forbidden = new ScriptWorkerOptions { Docker = new DockerRunnerOptions { AllowNetwork = false } };
        ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Sh, Code = "x" }, forbidden, false).NetworkMode.Should().Be("none");

        var act = () => ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Python, Code = "x" }, forbidden, hasDependencies: true);
        act.Should().Throw<PermanentJobException>().WithMessage("*network*");
    }

    [Theory]
    [InlineData(8, null)]
    [InlineData(0, "16g")]
    [InlineData(-1, null)]
    [InlineData(0, "lots")]
    public void ResolveDocker_ShouldRefuseLimitsPastTheWorkerBounds(double cpu, string memory)
    {
        var act = () => ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Sh, Code = "x", CpuLimit = cpu, MemoryLimit = memory }, new ScriptWorkerOptions(), false);

        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void ResolveDocker_ShouldUseRequestedLimitsWithinBounds()
    {
        var settings = ScriptRunSettings.ResolveDocker(new ScriptJobData { Language = ScriptLanguage.Sh, Code = "x", CpuLimit = 0.5, MemoryLimit = "2g" }, new ScriptWorkerOptions(), false);

        settings.NanoCpus.Should().Be(500_000_000);
        settings.MemoryBytes.Should().Be(2L * 1024 * 1024 * 1024);
    }

    [Fact]
    public void EnsureRunnerAllowed_ShouldRefuseTheProcessRunnerByDefault()
    {
        var data = new ScriptJobData { Runner = ScriptRunnerKind.Process, Code = "x" };

        var act = () => ScriptRunSettings.EnsureRunnerAllowed(data, new ScriptWorkerOptions());
        act.Should().Throw<PermanentJobException>().WithMessage("*AllowProcessRunner*");

        ScriptRunSettings.EnsureRunnerAllowed(data, new ScriptWorkerOptions { AllowProcessRunner = true });
    }

    [Fact]
    public void ResolveTimeoutSeconds_ShouldApplyTheWorkerBound()
    {
        ScriptRunSettings.ResolveTimeoutSeconds(new ScriptJobData { TimeoutSeconds = 30 }, new ScriptWorkerOptions()).Should().Be(30);
        ScriptRunSettings.ResolveTimeoutSeconds(new ScriptJobData(), new ScriptWorkerOptions { MaxTimeoutSeconds = 600 }).Should().Be(600);

        var act = () => ScriptRunSettings.ResolveTimeoutSeconds(new ScriptJobData { TimeoutSeconds = 601 }, new ScriptWorkerOptions { MaxTimeoutSeconds = 600 });
        act.Should().Throw<PermanentJobException>();
    }

    [Fact]
    public void Validate_ShouldAcceptTheDefaults() => ScriptRunSettings.Validate(new ScriptWorkerOptions { AllowProcessRunner = true }).Should().BeEmpty();

    [Fact]
    public void Validate_ShouldReportBrokenOptions()
    {
        var options = new ScriptWorkerOptions
        {
            MaxLoggedLines = -1,
            Docker = new DockerRunnerOptions
            {
                DefaultMemoryLimit = "8g",
                MaxMemoryLimit = "4g",
                DefaultCpuLimit = 8,
                NetworkMode = "host",
                Endpoint = "not a uri",
            },
        };
        options.Docker.Images[ScriptLanguage.Python] = "";

        var errors = ScriptRunSettings.Validate(options);

        errors.Should().Contain(e => e.Contains("MaxLoggedLines"));
        errors.Should().Contain(e => e.Contains("Images:Python"));
        errors.Should().Contain(e => e.Contains("DefaultMemoryLimit is more than MaxMemoryLimit"));
        errors.Should().Contain(e => e.Contains("DefaultCpuLimit is more than MaxCpuLimit"));
        errors.Should().Contain(e => e.Contains("'host'"));
        errors.Should().Contain(e => e.Contains("Endpoint"));
    }

    [Theory]
    [InlineData("512m", 512L * 1024 * 1024)]
    [InlineData("2g", 2L * 1024 * 1024 * 1024)]
    [InlineData("256MiB", 256L * 1024 * 1024)]
    [InlineData("1.5g", 1610612736)]
    [InlineData("1024", 1024)]
    [InlineData("64k", 65536)]
    public void TryParseMemory_ShouldParseDockerSizes(string text, long expected)
    {
        ContainerLimits.TryParseMemory(text, out var bytes).Should().BeTrue();
        bytes.Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("-1g")]
    [InlineData("0")]
    [InlineData("12x")]
    public void TryParseMemory_ShouldRejectOtherText(string text) => ContainerLimits.TryParseMemory(text, out _).Should().BeFalse();

    [Theory]
    [InlineData("python", "python:latest")]
    [InlineData("python:3.13-slim", "python:3.13-slim")]
    [InlineData("localhost:5000/tools", "localhost:5000/tools:latest")]
    [InlineData("localhost:5000/tools:1", "localhost:5000/tools:1")]
    [InlineData("alpine@sha256:abc", "alpine@sha256:abc")]
    public void NormalizeImage_ShouldAddLatestOnlyWhenThereIsNoTag(string image, string expected) => ContainerLimits.NormalizeImage(image).Should().Be(expected);
}
