using ContainerWorker.Jobs;
using ContainerWorker.Options;
using ContainerWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace Milvaion.UnitTests.ContainerWorkerTests;

[Trait("Worker Unit Tests", "ContainerWorker service containers: planning, endpoints and expiry.")]
public class ServiceContainersTests
{
    private static StartServiceContainerJobData Browser(Action<StartServiceContainerJobData> change = null)
    {
        var data = new StartServiceContainerJobData { Image = "chromedp/headless-shell:latest", Port = 9222 };
        change?.Invoke(data);
        return data;
    }

    [Fact]
    public void Plan_ShouldUseTheRunRules_AndTheWorkersDefaultLifetime()
    {
        var spec = ServiceContainers.Plan(Browser(d => d.MemoryLimit = "1g"), new DockerOptions());

        spec.Run.Image.Should().Be("chromedp/headless-shell:latest");
        spec.Run.NetworkMode.Should().Be("bridge");
        spec.Run.MemoryBytes.Should().Be(1L << 30);
        spec.Port.Should().Be(9222);
        spec.LifetimeSeconds.Should().Be(900);
        spec.Publish.Should().BeFalse();
        spec.ReadyCheck.Should().Be(ServiceReadyCheck.Tcp);
    }

    [Fact]
    public void Plan_ShouldRefuse_WhatTheWorkerDoesNotAllow()
    {
        var options = new DockerOptions { AllowedImagePrefixes = ["registry.example.com/"] };

        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(), options)).Should().Throw<PermanentJobException>().WithMessage("*not allowed*");
        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(), new DockerOptions { AllowNetwork = false })).Should().Throw<PermanentJobException>().WithMessage("*network*");
        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(), new DockerOptions { Services = new() { Enabled = false } })).Should().Throw<PermanentJobException>().WithMessage("*Services:Enabled*");
        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(d => d.Port = 0), new DockerOptions())).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(d => d.ReadyTimeoutSeconds = 0), new DockerOptions())).Should().Throw<PermanentJobException>();
        FluentActions.Invoking(() => ServiceContainers.Plan(Browser(d => d.Network = "host"), new DockerOptions())).Should().Throw<PermanentJobException>();
    }

    [Theory]
    [InlineData(0, 900)]
    [InlineData(120, 120)]
    [InlineData(3600, 3600)]
    public void Lifetime_ShouldBeTheJobsOwn_OrTheDefault(int requested, int expected)
        => ServiceContainers.ResolveLifetime(requested, new ServiceContainerOptions()).Should().Be(expected);

    [Fact]
    public void Lifetime_ShouldBeRefused_AboveTheMaximum_OrBelowZero()
    {
        FluentActions.Invoking(() => ServiceContainers.ResolveLifetime(3601, new ServiceContainerOptions())).Should().Throw<PermanentJobException>().WithMessage("*MaxLifetimeSeconds*");
        FluentActions.Invoking(() => ServiceContainers.ResolveLifetime(-1, new ServiceContainerOptions())).Should().Throw<PermanentJobException>();
        ServiceContainers.ResolveLifetime(0, new ServiceContainerOptions { DefaultLifetimeSeconds = 5000, MaxLifetimeSeconds = 600 }).Should().Be(600);
    }

    [Fact]
    public void Endpoint_ShouldBeTheContainersAddress_WhenNothingIsPublished()
    {
        var spec = ServiceContainers.Plan(Browser(), new DockerOptions());

        ServiceContainers.BuildEndpoint(spec, new ServiceContainerOptions(), "milvaion-svc-1", "172.17.0.5", null)
                         .Should().Be(("172.17.0.5", 9222, "http://172.17.0.5:9222"));

        ServiceContainers.BuildEndpoint(spec, new ServiceContainerOptions(), "milvaion-svc-1", null, null).Endpoint
                         .Should().Be("http://milvaion-svc-1:9222");
    }

    [Fact]
    public void Endpoint_ShouldBeTheAdvertisedHostAndHostPort_WhenPublished()
    {
        var services = new ServiceContainerOptions { AdvertisedHost = "10.0.0.12" };
        var spec = ServiceContainers.Plan(Browser(), new DockerOptions { Services = services });

        spec.Publish.Should().BeTrue();
        ServiceContainers.BuildEndpoint(spec, services, "milvaion-svc-1", "172.17.0.5", "49153").Should().Be(("10.0.0.12", 49153, "http://10.0.0.12:49153"));
        FluentActions.Invoking(() => ServiceContainers.BuildEndpoint(spec, services, "milvaion-svc-1", "172.17.0.5", null)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Expiry_ShouldBeReadFromTheLabels_AndOnlyForServiceContainers()
    {
        var now = DateTimeOffset.UtcNow;
        var live = ServiceContainers.Labels(Guid.NewGuid(), now.AddMinutes(5));
        var expired = ServiceContainers.Labels(Guid.NewGuid(), now.AddSeconds(-1));
        var unreadable = new Dictionary<string, string> { [ServiceContainers.WorkerLabel] = ServiceContainers.ServiceValue, [ServiceContainers.ExpiresLabel] = "soon" };
        var run = new Dictionary<string, string> { [ServiceContainers.WorkerLabel] = "container", [ServiceContainers.ExpiresLabel] = "0" };

        ServiceContainers.IsExpired(live, now).Should().BeFalse();
        ServiceContainers.IsExpired(expired, now).Should().BeTrue();
        ServiceContainers.IsExpired(unreadable, now).Should().BeTrue();
        ServiceContainers.IsExpired(run, now).Should().BeFalse();
        ServiceContainers.IsServiceContainer(run).Should().BeFalse();
        ServiceContainers.IsServiceContainer(null).Should().BeFalse();
    }

    [Fact]
    public void Validator_ShouldRefuse_BadServiceSettings()
    {
        var options = new ContainerWorkerOptions();
        options.Docker.Services = new() { DefaultLifetimeSeconds = 7200, MaxLifetimeSeconds = 3600, AdvertisedHost = "not a host", PublishAddress = "localhost", ReaperIntervalSeconds = 1 };

        var errors = ContainerOptionsValidator.Validate(options);

        errors.Should().Contain(e => e.Contains("DefaultLifetimeSeconds"));
        errors.Should().Contain(e => e.Contains("AdvertisedHost"));
        errors.Should().Contain(e => e.Contains("PublishAddress"));
        errors.Should().Contain(e => e.Contains("ReaperIntervalSeconds"));
        ContainerOptionsValidator.Validate(new ContainerWorkerOptions()).Should().BeEmpty();
    }
}
