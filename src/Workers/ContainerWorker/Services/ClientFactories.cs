using ContainerWorker.Options;
using Docker.DotNet;
using k8s;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace ContainerWorker.Services;

/// <summary>
/// Creates Docker Engine clients for the configured endpoint.
/// </summary>
public class DockerClientFactory(IOptions<ContainerWorkerOptions> options)
{
    private readonly string _endpoint = options.Value.Docker?.Endpoint;

    /// <summary>
    /// A new client; dispose it after use.
    /// </summary>
    public virtual IDockerClient Create()
    {
        var builder = new DockerClientBuilder();

        if (!string.IsNullOrWhiteSpace(_endpoint))
            builder = builder.WithEndpoint(new Uri(_endpoint));

        return builder.Build();
    }
}

/// <summary>
/// Creates the Kubernetes client, once, from the in-cluster service account or a kubeconfig.
/// </summary>
public sealed class KubernetesClientFactory(IOptions<ContainerWorkerOptions> options) : IDisposable
{
    private readonly KubernetesOptions _options = options.Value.Kubernetes ?? new KubernetesOptions();
    private readonly Lock _lock = new();
    private Kubernetes _client;

    /// <summary>
    /// The shared client. Throws <see cref="PermanentJobException"/> when the Kubernetes jobs are turned off.
    /// </summary>
    public IKubernetes Get()
    {
        if (!_options.Enabled)
            throw new PermanentJobException("The Kubernetes jobs are turned off on this worker (ContainerWorker:Kubernetes:Enabled is false).");

        lock (_lock)
        {
            return _client ??= new Kubernetes(BuildConfig());
        }
    }

    private KubernetesClientConfiguration BuildConfig()
    {
        var inCluster = _options.ConfigMode switch
        {
            KubernetesConfigMode.InCluster => true,
            KubernetesConfigMode.KubeConfig => false,
            _ => KubernetesClientConfiguration.IsInCluster(),
        };

        if (inCluster)
            return KubernetesClientConfiguration.InClusterConfig();

        var path = string.IsNullOrWhiteSpace(_options.KubeConfigPath) ? null : _options.KubeConfigPath;
        var context = string.IsNullOrWhiteSpace(_options.Context) ? null : _options.Context;

        return KubernetesClientConfiguration.BuildConfigFromConfigFile(path, context);
    }

    /// <inheritdoc/>
    public void Dispose() => _client?.Dispose();
}
