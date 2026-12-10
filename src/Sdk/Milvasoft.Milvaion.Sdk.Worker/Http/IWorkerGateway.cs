using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Worker.Options;

namespace Milvasoft.Milvaion.Sdk.Worker.Http;

/// <summary>
/// The API's worker gateway, whatever carries it: HTTP requests (<see cref="WorkerGatewayClient"/>) or one gRPC stream
/// (<see cref="Grpc.GrpcGatewayConnection"/>). Errors look the same on both: <see cref="WorkerGatewayException"/> with the
/// HTTP status the gateway would have answered.
/// </summary>
internal interface IWorkerGateway : IDisposable
{
    /// <summary>Where the gateway is, for messages.</summary>
    string Address { get; }

    /// <summary>Checks that the gateway answers and accepts the key.</summary>
    Task PingAsync(CancellationToken cancellationToken);

    /// <summary>Completes once this worker instance has registered.</summary>
    Task WaitUntilRegisteredAsync(CancellationToken cancellationToken);

    /// <summary>Sends a worker message that a broker would carry in <paramref name="queue"/>.</summary>
    Task PublishAsync(string queue, ReadOnlyMemory<byte> body, CancellationToken cancellationToken);

    /// <summary>Renews leases.</summary>
    Task<GatewayRenewResponse> RenewAsync(List<GatewayLease> leases, CancellationToken cancellationToken);

    /// <summary>Settles a job. False if the lease was not held any more.</summary>
    Task<bool> SettleAsync(GatewaySettleRequest settlement, CancellationToken cancellationToken);
}

/// <summary>
/// Creates the gateway of the configured transport.
/// </summary>
internal static class WorkerGatewayFactory
{
    /// <summary>
    /// A gRPC connection (shared by every user in the instance, one stream) or an HTTP client.
    /// </summary>
    public static IWorkerGateway Create(WorkerOptions options, IMilvaLogger logger)
        => options.UsesGrpc ? Grpc.GrpcGatewayConnection.Acquire(options, logger) : new WorkerGatewayClient(options, logger);
}

/// <summary>
/// Sends worker → API traffic through a gateway it shares with the rest of the instance, and releases its share when disposed.
/// </summary>
internal sealed class GatewayQueuePublisher(IWorkerGateway gateway) : Kafka.IQueuePublisher
{
    public Task PublishAsync(string queue, ReadOnlyMemory<byte> body, bool persistent, string key, CancellationToken cancellationToken)
        => gateway.PublishAsync(queue, body, cancellationToken);

    public ValueTask DisposeAsync()
    {
        gateway.Dispose();

        return ValueTask.CompletedTask;
    }
}
