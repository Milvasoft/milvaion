using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using System.Diagnostics;

namespace Milvasoft.Milvaion.Sdk.Worker.Http;

/// <summary>
/// Leases jobs from the API's worker gateway with long polls. One consumer per worker instance, for every job type.
/// </summary>
/// <remarks>
/// A job is leased only when the instance has a free slot, and types at their own limit are left out of the request.
/// Leases are renewed while their jobs run; a worker that dies stops renewing, and the API delivers its jobs again.
/// A retry is scheduled by the API, so a failed job holds no slot while it waits.
/// </remarks>
public sealed class HttpJobConsumer : GatewayJobConsumer
{
    // The gateway hands out at most 100 per request.
    private const int _maxJobsPerRequest = 100;

    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _minimumPollTime = TimeSpan.FromSeconds(1);

    private readonly WorkerGatewayClient _client;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpJobConsumer"/> class.
    /// </summary>
    public HttpJobConsumer(IServiceProvider serviceProvider,
                           IOptions<WorkerOptions> options,
                           IOptions<JobConsumerOptions> jobConsumerOptions,
                           IMilvaLogger logger,
                           WorkerGatewayClient client,
                           OutboxService outboxService = null) : base(serviceProvider, options, jobConsumerOptions, logger, client, outboxService)
    {
        _client = client;
    }

    private protected override async Task LeaseJobsAsync(CancellationToken stoppingToken)
    {
        _logger?.Information("Worker {InstanceId} leasing jobs over HTTP. MaxParallelJobs: {MaxParallel}", _options.InstanceId, _options.MaxParallelJobs);

        while (!stoppingToken.IsCancellationRequested)
            await LeaseOnceAsync(stoppingToken);
    }

    private async Task LeaseOnceAsync(CancellationToken stoppingToken)
    {
        await _slots.WaitAsync(stoppingToken);

        var taken = 1;

        while (taken < _maxJobsPerRequest && _slots.Wait(0))
            taken++;

        try
        {
            var watch = Stopwatch.StartNew();
            var response = await _client.LeaseAsync(taken, FullJobTypes(), stoppingToken);

            LeaseSeconds = response.LeaseSeconds;

            foreach (var job in response.Jobs)
            {
                taken--;

                Start(new HttpJobDelivery(job), stoppingToken);
            }

            // The API answers at once while it shuts down.
            if (response.Jobs.Count == 0 && watch.Elapsed < _minimumPollTime)
                await Task.Delay(_minimumPollTime, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warning(ex, "Worker {InstanceId} could not lease jobs. Trying again in {Delay}s.", _options.InstanceId, _errorDelay.TotalSeconds);

            await Task.Delay(_errorDelay, stoppingToken);
        }
        finally
        {
            if (taken > 0)
                _slots.Release(taken);
        }
    }
}
