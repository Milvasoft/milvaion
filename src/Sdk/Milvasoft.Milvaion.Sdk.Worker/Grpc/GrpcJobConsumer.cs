using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;

namespace Milvasoft.Milvaion.Sdk.Worker.Grpc;

/// <summary>
/// Runs the jobs the gRPC worker gateway pushes. One consumer per worker instance, for every job type.
/// </summary>
/// <remarks>
/// Every free slot is offered to the gateway as a credit, together with the job types at their limit; the gateway
/// dispatches only against credits, so a job arrives with its slot already reserved. Renewal, settlement, retries and
/// fencing are the HTTP consumer's (<see cref="GatewayJobConsumer"/>), over the stream.
/// </remarks>
public sealed class GrpcJobConsumer : GatewayJobConsumer
{
    private readonly GrpcGatewayConnection _connection;

    /// <summary>
    /// Initializes a new instance of the <see cref="GrpcJobConsumer"/> class.
    /// </summary>
    public GrpcJobConsumer(IServiceProvider serviceProvider,
                           IOptions<WorkerOptions> options,
                           IOptions<JobConsumerOptions> jobConsumerOptions,
                           IMilvaLogger logger,
                           GrpcGatewayConnection connection,
                           OutboxService outboxService = null) : base(serviceProvider, options, jobConsumerOptions, logger, connection, outboxService)
    {
        _connection = connection;
    }

    private protected override async Task LeaseJobsAsync(CancellationToken stoppingToken)
    {
        _logger?.Information("Worker {InstanceId} receives jobs over gRPC. MaxParallelJobs: {MaxParallel}", _options.InstanceId, _options.MaxParallelJobs);

        var offering = OfferSlotsAsync(stoppingToken);

        try
        {
            await foreach (var dispatched in _connection.Jobs.ReadAllAsync(stoppingToken))
            {
                LeaseSeconds = _connection.LeaseSeconds;

                // A job without a credit has no slot reserved for it.
                if (!dispatched.Credited && !_slots.Wait(0))
                {
                    _logger?.Warning("Job message {Id} came without a free slot. Giving it back.", dispatched.Job.Id);

                    await SettleAsync(new HttpJobDelivery(dispatched.Job), new GatewaySettleRequest { Settlement = GatewaySettlement.Requeue });
                    continue;
                }

                Start(new HttpJobDelivery(dispatched.Job), stoppingToken);
            }
        }
        finally
        {
            // Nothing more is dispatched; jobs already on their way go back to the queue at once instead of waiting for their leases.
            await _connection.StopDispatchAsync(CancellationToken.None);

            while (_connection.Jobs.TryRead(out var late))
                await SettleAsync(new HttpJobDelivery(late.Job), new GatewaySettleRequest { Settlement = GatewaySettlement.Requeue });

            try
            {
                await offering;
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
        }
    }

    /// <summary>
    /// Offers every slot that becomes free to the gateway.
    /// </summary>
    private async Task OfferSlotsAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            await _slots.WaitAsync(stoppingToken);

            var taken = 1;

            while (_slots.Wait(0))
                taken++;

            _connection.GrantCredits(taken, FullJobTypes());
        }
    }

    private protected override void OnJobTypeSlotsChanged() => _connection.GrantCredits(0, FullJobTypes());
}
