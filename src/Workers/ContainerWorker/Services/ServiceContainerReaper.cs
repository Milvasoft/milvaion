using ContainerWorker.Options;
using Docker.DotNet.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ContainerWorker.Services;

/// <summary>
/// Removes service containers whose lifetime ended. It finds them by their labels, so containers started before a
/// restart, or by another instance of the worker on the same Docker host, are removed too.
/// </summary>
public sealed class ServiceContainerReaper(IOptions<ContainerWorkerOptions> options, DockerClientFactory clientFactory, ILogger<ServiceContainerReaper> logger) : BackgroundService
{
    private readonly DockerOptions _docker = options.Value.Docker ?? new DockerOptions();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_docker.Enabled || _docker.Services?.Enabled != true)
            return;

        var interval = TimeSpan.FromSeconds(Math.Max(5, _docker.Services.ReaperIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReapAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Expired service containers could not be checked");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task ReapAsync(CancellationToken cancellationToken)
    {
        using var client = clientFactory.Create();

        var containers = await client.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = true,
            Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [$"{ServiceContainers.WorkerLabel}={ServiceContainers.ServiceValue}"] = true } },
        }, cancellationToken);

        var now = DateTimeOffset.UtcNow;

        foreach (var container in containers.Where(c => ServiceContainers.IsExpired(c.Labels, now)))
        {
            try
            {
                await client.Containers.RemoveContainerAsync(container.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, cancellationToken);
                logger.LogInformation("Removed expired service container {ContainerId} ({Image})", container.ID[..12], container.Image);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Expired service container {ContainerId} could not be removed", container.ID[..12]);
            }
        }
    }
}
