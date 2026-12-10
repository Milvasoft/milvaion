using Docker.DotNet;
using Microsoft.Extensions.Options;
using ScriptWorker.Options;

namespace ScriptWorker.Runners;

/// <summary>
/// Creates Docker Engine clients for the configured endpoint.
/// </summary>
public class DockerClientFactory(IOptions<ScriptWorkerOptions> options)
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
