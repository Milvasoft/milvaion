using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// What the worker gateway does for a worker, whatever carries the request: the HTTP gateway (WorkerGatewayController)
/// and the gRPC gateway (one stream per worker) both call it, so authorization by project, registration, leases,
/// fencing and cancellations behave the same on both. Implemented by <see cref="WorkerGatewayService"/> (PostgreSQL transport)
/// and RabbitMQWorkerGatewayService (RabbitMQ transport).
/// </summary>
public interface IWorkerGatewayOperations
{
    /// <summary>Seconds until a lease that is not renewed expires.</summary>
    int LeaseSeconds { get; }

    /// <inheritdoc cref="WorkerGatewayService.RegisterAsync"/>
    Task<GatewayRegistration> RegisterAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.IsRegisteredAsync"/>
    Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.HeartbeatAsync"/>
    Task HeartbeatAsync(WorkerHeartbeatMessage heartbeat, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.StatusesAsync"/>
    Task<int> StatusesAsync(GatewayCaller caller, string workerId, List<JobStatusUpdateMessage> messages, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.LogsAsync"/>
    Task<int> LogsAsync(GatewayCaller caller, string workerId, List<WorkerLogMessage> logs, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.LeaseAsync"/>
    Task<GatewayLeaseResponse> LeaseAsync(GatewayCaller caller, GatewayLeaseRequest request, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.RenewAsync"/>
    Task<GatewayRenewResponse> RenewAsync(GatewayCaller caller, GatewayRenewRequest request, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.SettleAsync"/>
    Task<bool> SettleAsync(GatewayCaller caller, GatewaySettleRequest request, CancellationToken cancellationToken);

    /// <inheritdoc cref="WorkerGatewayService.CancellationsAsync"/>
    Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// The connection of a worker instance (a gRPC stream) is gone. What was delivered for it and not handed out goes back.
    /// Nothing to do where leases live in the database.
    /// </summary>
    Task ReleaseAsync(GatewayCaller caller, string workerId, string instanceId) => Task.CompletedTask;

    /// <summary>
    /// Queues job registrations of an external scheduler (Quartz, Hangfire) that has no broker to publish to. Returns how
    /// many were accepted.
    /// </summary>
    Task<int> ExternalRegistrationsAsync(GatewayCaller caller, List<ExternalJobRegistrationMessage> messages, CancellationToken cancellationToken);

    /// <summary>
    /// Queues occurrence events of an external scheduler. Returns how many were accepted.
    /// </summary>
    Task<int> ExternalOccurrencesAsync(GatewayCaller caller, List<ExternalJobOccurrenceMessage> messages, CancellationToken cancellationToken);
}
