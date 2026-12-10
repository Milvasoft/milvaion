using Grpc.Core;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Grpc;
using Milvasoft.Milvaion.Sdk.Models;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;

namespace Milvaion.Api.Grpc;

/// <summary>
/// One worker instance's stream. Everything it does goes through <see cref="IWorkerGatewayOperations"/>, the service of
/// the HTTP gateway, so project scoping, registration, leases, fencing and cancellations are the HTTP gateway's; only the
/// transport differs: jobs and cancellations are pushed as they arrive instead of being polled for.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Dispatch: a lease request for at most as many jobs as the worker has credits, waiting on the queue like a long poll.</item>
/// <item>Cancellations: a wait for the cancellations of the occurrences dispatched on the stream (and those the worker
/// reports in its Hello), pushed at once.</item>
/// <item>Requests of the worker are handled one after another, in order, and answered with an Ack (or RenewResult).</item>
/// <item>Drain: on shutdown or when the stream reaches its maximum age the worker is told to reconnect; settlements and
/// status updates are still served for a grace period.</item>
/// </list>
/// </remarks>
internal sealed class WorkerGatewayStreamSession(GatewayCaller caller,
                                                 IWorkerGatewayOperations gateway,
                                                 WorkerGatewayGrpcOptions options,
                                                 IHostApplicationLifetime lifetime,
                                                 ILogger logger)
{
    // The same limits as the HTTP gateway.
    private const int _maxItems = 1000;
    private const int _maxJobsPerLease = 100;

    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _minimumPollTime = TimeSpan.FromSeconds(1);

    private readonly CreditWindow _credits = new(Math.Max(1, options.MaxCreditsPerStream));
    private readonly Channel<GatewayFrame> _outbox = Channel.CreateUnbounded<GatewayFrame>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<long, Guid> _dispatched = new();
    private readonly ConcurrentDictionary<Guid, byte> _running = new();
    private readonly Lock _wakeLock = new();
    private CancellationTokenSource _leaseWake;
    private volatile List<string> _excluded = [];
    private volatile bool _draining;
    private string _workerId;
    private string _instanceId;

    /// <summary>
    /// Jobs dispatched on the stream and not settled yet. For tests and diagnostics.
    /// </summary>
    internal int Dispatched => _dispatched.Count;

    /// <summary>
    /// Serves the stream until the worker closes it, the call ends, or the drain grace period is over.
    /// </summary>
    public async Task RunAsync(IAsyncStreamReader<WorkerFrame> requests, IServerStreamWriter<GatewayFrame> responses, CancellationToken callToken)
    {
        await StartAsync(requests, callToken);

        using var loops = CancellationTokenSource.CreateLinkedTokenSource(callToken);

        var writing = WriteLoopAsync(responses, callToken);

        Send(new GatewayFrame
        {
            Welcome = new Welcome
            {
                LeaseSeconds = gateway.LeaseSeconds,
                MaxMessageBytes = options.MaxMessageBytes,
                MaxStreamSeconds = Math.Max(0, options.MaxStreamMinutes) * 60
            }
        });

        logger.LogInformation("Worker {WorkerId} ({InstanceId}) connected to the gRPC gateway with {Credits} credit(s)", _workerId, _instanceId, _credits.Available);

        var dispatching = Task.Run(() => DispatchLoopAsync(loops.Token), CancellationToken.None);
        var cancelling = Task.Run(() => CancellationLoopAsync(loops.Token), CancellationToken.None);
        var reading = ReadLoopAsync(requests, callToken);
        var due = WaitUntilDrainIsDueAsync(loops.Token);

        try
        {
            if (await Task.WhenAny(reading, due) == due && !reading.IsCompleted && !callToken.IsCancellationRequested)
            {
                // Dispatch stops first, so the worker gets no job it would have to give back.
                _draining = true;
                Wake();

                Send(new GatewayFrame { Drain = new Drain { Reason = lifetime.ApplicationStopping.IsCancellationRequested ? "The API is stopping." : "The stream reached its maximum age." } });

                await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(Math.Max(1, options.DrainGraceSeconds)), callToken));
            }
        }
        catch (OperationCanceledException)
        {
            // The call ended.
        }
        finally
        {
            await loops.CancelAsync();

            await Task.WhenAll(Quietly(dispatching), Quietly(cancelling), Quietly(due));

            // The answers that are queued still go out.
            _outbox.Writer.TryComplete();

            await Quietly(writing);
            await Quietly(reading);

            // Messages delivered for this instance and not handed out go back to their queues (RabbitMQ).
            if (_workerId != null)
                await Quietly(gateway.ReleaseAsync(caller, _workerId, _instanceId));

            logger.LogInformation("Worker {WorkerId} ({InstanceId}) left the gRPC gateway with {Count} unsettled job(s); their leases expire unless renewed on another stream", _workerId, _instanceId, _dispatched.Count);
        }
    }

    /// <summary>
    /// Reads the Hello and registers the worker as POST /register would.
    /// </summary>
    private async Task StartAsync(IAsyncStreamReader<WorkerFrame> requests, CancellationToken callToken)
    {
        using var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(callToken);

        helloTimeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.HelloTimeoutSeconds)));

        bool read;

        try
        {
            read = await requests.MoveNext(helloTimeout.Token);
        }
        catch (OperationCanceledException) when (!callToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "The stream must start with a Hello frame."));
        }

        if (!read || requests.Current.KindCase != WorkerFrame.KindOneofCase.Hello)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The stream must start with a Hello frame."));

        var hello = requests.Current.Hello;
        WorkerDiscoveryRequest registration;

        try
        {
            registration = GatewayGrpcMapping.FromJson<WorkerDiscoveryRequest>(hello.RegistrationJson);
        }
        catch (JsonException)
        {
            registration = null;
        }

        if (registration == null)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Hello.registration_json must be the worker's registration."));

        switch (await gateway.RegisterAsync(caller, registration, callToken))
        {
            case GatewayRegistration.Registered:
                break;
            case GatewayRegistration.TakenByAnotherProject:
                throw new RpcException(new Status(StatusCode.PermissionDenied, "The worker id is used by another project."));
            default:
                throw new RpcException(new Status(StatusCode.InvalidArgument, "WorkerId must be 1 to 100 letters, digits, '.', '_' or '-', start with a letter or digit and not end with '.dead'. InstanceId is required."));
        }

        _workerId = registration.WorkerId;
        _instanceId = registration.InstanceId;
        _excluded = [.. hello.ExcludedJobTypes];
        _credits.Reset(hello.Credits);

        foreach (var occurrenceId in hello.RunningOccurrenceIds.ToOccurrenceIds().Take(_maxItems))
            _running[occurrenceId] = 0;
    }

    #region Loops

    private async Task WriteLoopAsync(IServerStreamWriter<GatewayFrame> responses, CancellationToken callToken)
    {
        await foreach (var frame in _outbox.Reader.ReadAllAsync(callToken))
            await responses.WriteAsync(frame, callToken);
    }

    private async Task ReadLoopAsync(IAsyncStreamReader<WorkerFrame> requests, CancellationToken callToken)
    {
        try
        {
            while (await requests.MoveNext(callToken))
                await HandleAsync(requests.Current, callToken);
        }
        catch (Exception ex)
        {
            // The worker went away, or sent a frame over the size limit.
            if (ex is not (OperationCanceledException or IOException) && !callToken.IsCancellationRequested)
                logger.LogWarning(ex, "The gRPC stream of worker {WorkerId} ({InstanceId}) broke", _workerId, _instanceId);
        }
    }

    private async Task WaitUntilDrainIsDueAsync(CancellationToken cancellationToken)
    {
        var age = options.MaxStreamMinutes > 0
            ? TimeSpan.FromMinutes(options.MaxStreamMinutes * (1 + (Random.Shared.NextDouble() * 0.1)))
            : Timeout.InfiniteTimeSpan;

        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);

        try
        {
            await Task.Delay(age, stopping.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The API is stopping.
        }
    }

    /// <summary>
    /// Leases jobs against the worker's credits and pushes them.
    /// </summary>
    private async Task DispatchLoopAsync(CancellationToken cancellationToken)
    {
        var waitSeconds = Math.Clamp(options.LeaseWaitSeconds, 1, 30);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await _credits.WaitAsync(cancellationToken);

                if (_draining)
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken);
                }

                var wanted = _credits.TryTake(_maxJobsPerLease);

                if (wanted == 0)
                    continue;

                var watch = Stopwatch.StartNew();
                GatewayLeaseResponse response;

                using (var wake = NewWake(cancellationToken))
                {
                    try
                    {
                        response = await gateway.LeaseAsync(caller, new GatewayLeaseRequest
                        {
                            WorkerId = _workerId,
                            InstanceId = _instanceId,
                            MaxJobs = wanted,
                            WaitSeconds = waitSeconds,
                            ExcludedJobTypes = [.. _excluded]
                        }, wake.Token);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        // Woken: the excluded job types changed or the stream drains. The lease request gives back what it claimed.
                        _credits.Return(wanted);
                        continue;
                    }
                    catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Could not lease jobs for worker {WorkerId} on the gRPC gateway", _workerId);

                        _credits.Return(wanted);

                        await Task.Delay(_errorDelay, cancellationToken);
                        continue;
                    }
                }

                var jobs = response.Jobs ?? [];

                _credits.Return(wanted - jobs.Count);

                for (var i = 0; i < jobs.Count; i++)
                {
                    var job = jobs[i];

                    if (cancellationToken.IsCancellationRequested)
                    {
                        // Nobody is left to receive them.
                        await RequeueAsync(jobs.Skip(i));
                        break;
                    }

                    _dispatched[job.Id] = job.OccurrenceId;
                    _running[job.OccurrenceId] = 0;

                    Send(new GatewayFrame { Job = job.ToFrame() });
                }

                // The API answers at once while it shuts down.
                if (jobs.Count == 0 && watch.Elapsed < _minimumPollTime)
                    await Task.Delay(_minimumPollTime, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The stream ended.
        }
    }

    private async Task RequeueAsync(IEnumerable<GatewayJob> jobs)
    {
        foreach (var job in jobs)
        {
            try
            {
                await gateway.SettleAsync(caller, new GatewaySettleRequest { WorkerId = _workerId, Id = job.Id, LeaseId = job.LeaseId, Settlement = GatewaySettlement.Requeue }, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not give back job message {Id}; it is delivered again when its lease expires", job.Id);
            }
        }
    }

    /// <summary>
    /// Pushes the cancellations of the occurrences on the stream as soon as they happen.
    /// </summary>
    private async Task CancellationLoopAsync(CancellationToken cancellationToken)
    {
        var waitSeconds = Math.Clamp(options.CancellationWaitSeconds, 1, 30);
        var sent = new HashSet<Guid>();

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                var response = await gateway.CancellationsAsync(caller, new GatewayCancellationRequest
                {
                    WorkerId = _workerId,
                    OccurrenceIds = [.. _running.Keys.Take(_maxItems)],
                    WaitSeconds = waitSeconds
                }, cancellationToken);

                // A signalled occurrence may be another instance's; it is sent once, and the worker ignores what does not run there.
                var cancelled = (response.OccurrenceIds ?? []).Where(id => _running.TryRemove(id, out _) | sent.Add(id)).Distinct().ToList();

                if (sent.Count > 10_000)
                    sent.Clear();

                if (cancelled.Count > 0)
                    Send(new GatewayFrame { Cancel = cancelled.ToCancelFrame() });
                else if (watch.Elapsed < _minimumPollTime)
                    await Task.Delay(_minimumPollTime, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Could not wait for cancellations of worker {WorkerId} on the gRPC gateway", _workerId);

                try
                {
                    await Task.Delay(_errorDelay, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    #endregion

    #region Requests

    private async Task HandleAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        try
        {
            switch (frame.KindCase)
            {
                case WorkerFrame.KindOneofCase.Credits:
                    Grant(frame.Credits);
                    break;

                case WorkerFrame.KindOneofCase.Register:
                    await RegisterAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Heartbeat:
                    await HeartbeatAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Statuses:
                    await StatusesAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Logs:
                    await LogsAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Settle:
                    await SettleAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Renew:
                    await RenewAsync(frame, cancellationToken);
                    break;

                case WorkerFrame.KindOneofCase.Drain:
                    _draining = true;
                    Wake();
                    Answer(frame, accepted: 0);
                    break;

                default:
                    Refuse(frame, StatusCode.InvalidArgument, $"Frame {frame.KindCase} is not expected here.");
                    break;
            }
        }
        catch (JsonException)
        {
            Refuse(frame, StatusCode.InvalidArgument, $"The JSON of the {frame.KindCase} frame could not be read.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The gRPC gateway could not handle a {Kind} frame of worker {WorkerId}", frame.KindCase, _workerId);

            // Transient for the worker: it keeps the message and sends it again.
            Refuse(frame, StatusCode.Unavailable, "The gateway could not handle the request.");
        }
    }

    private void Grant(Credits credits)
    {
        _credits.Grant(credits.Grant);

        var excluded = credits.ExcludedJobTypes.ToList();

        if (!excluded.SequenceEqual(_excluded, StringComparer.OrdinalIgnoreCase))
        {
            _excluded = excluded;

            // A lease request that waits with the old list would hold back jobs of a type that has room again.
            Wake();
        }
    }

    private async Task RegisterAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        var registration = GatewayGrpcMapping.FromJson<WorkerDiscoveryRequest>(frame.Register.Json);

        if (!IsOwnWorker(registration?.WorkerId))
        {
            Refuse(frame, StatusCode.InvalidArgument, "A stream serves the worker of its Hello only.");
            return;
        }

        switch (await gateway.RegisterAsync(caller, registration, cancellationToken))
        {
            case GatewayRegistration.Registered:
                Answer(frame, 1);
                break;
            case GatewayRegistration.TakenByAnotherProject:
                Refuse(frame, StatusCode.PermissionDenied, "The worker id is used by another project.");
                break;
            default:
                Refuse(frame, StatusCode.InvalidArgument, "The registration is not valid.");
                break;
        }
    }

    private async Task HeartbeatAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        var heartbeat = GatewayGrpcMapping.FromJson<WorkerHeartbeatMessage>(frame.Heartbeat.Json);

        if (heartbeat == null || !IsOwnWorker(heartbeat.WorkerId))
        {
            Refuse(frame, StatusCode.InvalidArgument, "A stream serves the worker of its Hello only.");
            return;
        }

        // As on every HTTP request: a registration that is gone (its key revoked, the database restored) is made again.
        if (!await gateway.IsRegisteredAsync(caller, _workerId, cancellationToken))
        {
            Refuse(frame, StatusCode.PermissionDenied, "This API key has not registered this worker.");
            return;
        }

        await gateway.HeartbeatAsync(heartbeat, cancellationToken);

        Answer(frame, 1);
    }

    private async Task StatusesAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        var batch = frame.Statuses.Json;

        if (batch.Count is 0 or > _maxItems)
        {
            Refuse(frame, StatusCode.InvalidArgument, $"Between 1 and {_maxItems} status updates are allowed.");
            return;
        }

        var messages = batch.Select(GatewayGrpcMapping.FromJson<JobStatusUpdateMessage>).ToList();

        if (messages.Any(m => m == null || !IsOwnWorker(m.WorkerId)))
        {
            Refuse(frame, StatusCode.InvalidArgument, "The status updates of a stream must be of its worker.");
            return;
        }

        Answer(frame, await gateway.StatusesAsync(caller, _workerId, messages, cancellationToken));
    }

    private async Task LogsAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        var batch = GatewayGrpcMapping.FromJson<WorkerLogBatchMessage>(frame.Logs.Json);

        if (batch?.Logs is null || batch.Logs.Count > _maxItems)
        {
            Refuse(frame, StatusCode.InvalidArgument, $"Between 0 and {_maxItems} log entries are allowed.");
            return;
        }

        Answer(frame, await gateway.LogsAsync(caller, _workerId, batch.Logs, cancellationToken));
    }

    private async Task SettleAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        var request = frame.Settle.ToModel(_workerId);

        if (!Enum.IsDefined(request.Settlement))
        {
            Refuse(frame, StatusCode.InvalidArgument, "Unknown settlement.");
            return;
        }

        var settled = await gateway.SettleAsync(caller, request, cancellationToken);

        // Settled or not, the job does not run on the stream under this lease any more.
        if (_dispatched.TryRemove(request.Id, out var occurrenceId))
            _running.TryRemove(occurrenceId, out _);

        if (settled)
            Answer(frame, 1);
        else
            Refuse(frame, StatusCode.FailedPrecondition, "The lease is not held. The job has been or will be delivered again.");
    }

    private async Task RenewAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        if (frame.Renew.Leases.Count > _maxItems)
        {
            Refuse(frame, StatusCode.InvalidArgument, $"Between 0 and {_maxItems} leases are allowed.");
            return;
        }

        var response = await gateway.RenewAsync(caller, frame.Renew.ToModel(_workerId), cancellationToken);

        Send(new GatewayFrame { Renewed = response.ToFrame(frame.Seq) });
    }

    #endregion

    private bool IsOwnWorker(string workerId) => string.Equals(workerId, _workerId, StringComparison.OrdinalIgnoreCase);

    private void Answer(WorkerFrame frame, int accepted)
    {
        if (frame.Seq != 0)
            Send(new GatewayFrame { Ack = new Ack { Seq = frame.Seq, Ok = true, Accepted = accepted } });
    }

    private void Refuse(WorkerFrame frame, StatusCode code, string message)
    {
        if (frame.Seq != 0)
            Send(new GatewayFrame { Ack = new Ack { Seq = frame.Seq, Ok = false, ErrorCode = ToCodeName(code), ErrorMessage = message } });
    }

    /// <summary>
    /// The canonical name of a status code, as gRPC writes it (PERMISSION_DENIED).
    /// </summary>
    internal static string ToCodeName(StatusCode code) => code switch
    {
        StatusCode.InvalidArgument => "INVALID_ARGUMENT",
        StatusCode.PermissionDenied => "PERMISSION_DENIED",
        StatusCode.FailedPrecondition => "FAILED_PRECONDITION",
        StatusCode.Unavailable => "UNAVAILABLE",
        _ => code.ToString().ToUpperInvariant()
    };

    private void Send(GatewayFrame frame) => _outbox.Writer.TryWrite(frame);

    private CancellationTokenSource NewWake(CancellationToken cancellationToken)
    {
        var wake = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        lock (_wakeLock)
            _leaseWake = wake;

        // A drain that came before the lease started would otherwise not interrupt it.
        if (_draining)
            wake.Cancel();

        return wake;
    }

    private void Wake()
    {
        lock (_wakeLock)
        {
            try
            {
                _leaseWake?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // That lease request has ended.
            }
        }
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or RpcException)
        {
            // The call has ended.
        }
    }
}
