using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Net;

namespace Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;

/// <summary>
/// Sends external scheduler events to the API's worker gateway, for installations without a broker
/// (<c>Worker:Transport:Type</c> Http or Grpc, the API on <c>MilvaionConfig:Transport:Type=Postgres</c>). The events go
/// over HTTP in both cases: with Grpc to <c>Worker:Grpc:FallbackBaseUrl</c>, or the gRPC endpoint when it is not set. The
/// jobs land in the project of the API key.
/// </summary>
public sealed class GatewayExternalEventTransport : IExternalEventTransport
{
    private readonly WorkerGatewayClient _client;
    private readonly IMilvaLogger _logger;

    /// <summary>
    /// Creates the transport for the gateway configured in <paramref name="workerOptions"/>.
    /// </summary>
    public GatewayExternalEventTransport(WorkerOptions workerOptions, IMilvaLogger logger, HttpMessageHandler handler = null)
    {
        _logger = logger;
        _client = new WorkerGatewayClient(HttpOptions(workerOptions), logger, handler);
    }

    /// <inheritdoc/>
    public async Task PublishAsync(string queue, byte[] body, CancellationToken cancellationToken)
    {
        try
        {
            await _client.PublishExternalAsync(queue, body, cancellationToken);
        }
        catch (WorkerGatewayException ex) when (ex.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnprocessableEntity)
        {
            // The gateway will never take this event, and retrying it would hold up every event behind it.
            _logger?.Error(ex, "The worker gateway refused an external scheduler event of queue {Queue}; it is dropped", queue);
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        _client.Dispose();

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// The HTTP gateway settings of <paramref name="options"/>: its own for Http, derived from the gRPC settings for Grpc.
    /// </summary>
    internal static WorkerOptions HttpOptions(WorkerOptions options)
    {
        if (!options.UsesGrpc)
            return options;

        var grpc = options.Grpc ?? throw new InvalidOperationException("Worker:Grpc is required when Worker:Transport:Type is Grpc.");

        var http = new WorkerOptions
        {
            WorkerId = options.WorkerId,
            Transport = new WorkerTransportSettings { Type = MessageTransportType.Http },
            Http = new HttpTransportSettings
            {
                BaseUrl = string.IsNullOrWhiteSpace(grpc.FallbackBaseUrl) ? grpc.Endpoint : grpc.FallbackBaseUrl,
                ApiKey = grpc.ApiKey,
                RequestTimeoutSeconds = grpc.RequestTimeoutSeconds
            }
        };

        http.SetInstanceId(options.InstanceId);

        return http;
    }
}
