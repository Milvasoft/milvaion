using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Grpc;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Milvasoft.Milvaion.Sdk.Worker.Http;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Threading.Channels;

namespace Milvasoft.Milvaion.Sdk.Worker.Grpc;

/// <summary>
/// A job pushed by the gateway.
/// </summary>
/// <param name="Job">The job, as the HTTP gateway hands it out.</param>
/// <param name="Credited">Whether it came against a credit the worker had offered. A job without one has no slot
/// waiting for it (it cannot happen with a gateway that keeps the protocol) and is given back if no slot is free.</param>
internal readonly record struct DispatchedJob(GatewayJob Job, bool Credited);

/// <summary>
/// The worker instance's one stream to the API's gRPC worker gateway. Everything the HTTP gateway client sends in separate
/// requests goes over it; jobs and cancellations come back on it as soon as the API has them.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Shared: every publisher and the consumer of an instance use the same connection (<see cref="Acquire"/>).</item>
/// <item>Lazy: the stream opens with the first registration, which its Hello carries; a connection used only for
/// <see cref="PingAsync"/> never opens one.</item>
/// <item>Reconnects with exponential backoff and full jitter. A new stream offers the free slots again and names the
/// occurrences still running, so nothing is lost: requests waiting for an answer fail with a transient error and their
/// callers (the outbox, the settlement retries) send them again.</item>
/// <item>Flow control: <see cref="GrantCredits"/> offers free slots; the gateway dispatches only against them.</item>
/// <item>Fallback: with <c>Worker:Grpc:FallbackToHttp</c>, an endpoint that does not speak gRPC makes the connection use
/// the HTTP gateway instead, with the same credits and the same jobs channel.</item>
/// </list>
/// </remarks>
public sealed class GrpcGatewayConnection : IWorkerGateway
{
    private const int _maxStatusesPerFrame = 500;
    private const int _settleAttempts = 3;
    private const string _apiKeyHeader = "x-apikey";

    private static readonly ConcurrentDictionary<string, GrpcGatewayConnection> _shared = new();
    private static readonly Lock _sharedLock = new();

    private readonly string _sharedKey;
    private int _references = 1;

    private readonly WorkerOptions _options;
    private readonly GrpcTransportSettings _settings;
    private readonly IMilvaLogger _logger;
    private readonly HttpMessageHandler _handler;
    private readonly TimeSpan _requestTimeout;
    private readonly ReconnectBackoff _backoff;
    private readonly Metadata _headers;

    private readonly Lock _sessionLock = new();
    private readonly CreditWindow _offered = new();
    private readonly Channel<DispatchedJob> _jobs = Channel.CreateUnbounded<DispatchedJob>(new UnboundedChannelOptions { SingleWriter = true });
    private readonly TaskCompletionSource _registered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _registrationKnown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource _stop = new();

    // Status updates wait here while a batch is on its way, and go out together with the next one.
    private readonly ConcurrentQueue<(ByteString Body, TaskCompletionSource Sent)> _statuses = new();
    private int _sendingStatuses;

    private GrpcChannel _channel;
    private WorkerGateway.WorkerGatewayClient _client;
    private volatile Session _session;
    private TaskCompletionSource _sessionReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile byte[] _registration;
    private volatile List<string> _excluded = [];
    private volatile bool _dispatchStopped;
    private volatile int _leaseSeconds = 60;
    private volatile WorkerGatewayClient _fallback;
    private Task _loop;
    private int _started;
    private int _notGrpcAttempts;
    private bool _everWelcomed;
    private long _seq;

    /// <summary>
    /// Initializes a new instance of the <see cref="GrpcGatewayConnection"/> class. Workers share one through <see cref="Acquire"/>.
    /// </summary>
    /// <param name="options">Worker options; <c>Grpc</c> must be valid.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="handler">HTTP handler, for tests (an in-memory server). A <see cref="SocketsHttpHandler"/> with keepalive pings when null.</param>
    /// <param name="random">Jitter source of the reconnection delays, for tests.</param>
    public GrpcGatewayConnection(WorkerOptions options, IMilvaLogger logger, HttpMessageHandler handler = null, Func<double> random = null)
    {
        _settings = (options.Grpc ?? new GrpcTransportSettings()).Validate();
        _options = options;
        _logger = logger;
        _handler = handler;
        _requestTimeout = TimeSpan.FromSeconds(Math.Max(1, _settings.RequestTimeoutSeconds));
        _backoff = new ReconnectBackoff(TimeSpan.FromMilliseconds(Math.Max(50, _settings.ReconnectInitialDelayMs)), TimeSpan.FromSeconds(Math.Max(1, _settings.ReconnectMaxDelaySeconds)), random);
        _headers = new Metadata { { _apiKeyHeader, _settings.ApiKey } };
        _sharedKey = SharedKey(options);
    }

    /// <summary>
    /// The instance's connection: created on first use, shared afterwards. Each call must be matched by a <see cref="Dispose"/>.
    /// </summary>
    public static GrpcGatewayConnection Acquire(WorkerOptions options, IMilvaLogger logger)
    {
        var key = SharedKey(options);

        lock (_sharedLock)
        {
            if (_shared.TryGetValue(key, out var existing))
            {
                existing._references++;

                return existing;
            }

            var connection = new GrpcGatewayConnection(options, logger);

            _shared[key] = connection;

            return connection;
        }
    }

    private static string SharedKey(WorkerOptions options) => $"{options.Grpc?.Endpoint?.TrimEnd('/')}|{options.WorkerId}|{options.InstanceId}";

    #region State

    /// <summary>
    /// Jobs pushed by the gateway, in order.
    /// </summary>
    internal ChannelReader<DispatchedJob> Jobs => _jobs.Reader;

    /// <summary>
    /// Seconds until a lease that is not renewed expires, from the gateway's Welcome.
    /// </summary>
    public int LeaseSeconds => _leaseSeconds;

    /// <summary>
    /// Whether a stream is open and welcomed.
    /// </summary>
    public bool IsConnected => _session?.Live == true || _fallback != null;

    /// <summary>
    /// Whether the connection gave up on gRPC and uses the HTTP gateway (<c>Worker:Grpc:FallbackToHttp</c>).
    /// </summary>
    public bool UsesHttpFallback => _fallback != null;

    /// <summary>
    /// Credits offered to the gateway and not used yet.
    /// </summary>
    internal int OfferedCredits => _offered.Available;

    /// <inheritdoc/>
    public string Address => _settings.Endpoint;

    #endregion

    #region Requests

    /// <summary>
    /// Checks that the gateway answers and accepts the key, without registering.
    /// </summary>
    /// <exception cref="WorkerGatewayException">The gateway refused the key (401/403) or is not available (503).</exception>
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        if (_fallback is { } fallback)
        {
            await fallback.PingAsync(cancellationToken);
            return;
        }

        try
        {
            await GetClient().PingAsync(new PingRequest(), _headers, DateTime.UtcNow + _requestTimeout, cancellationToken);
        }
        catch (Exception ex) when (_settings.FallbackToHttp && IsNotGrpc(ex) && !cancellationToken.IsCancellationRequested)
        {
            // The worker would fall back to HTTP once it connects, so the HTTP gateway is what has to answer.
            using var http = NewFallbackClient();

            await http.PingAsync(cancellationToken);
        }
        catch (RpcException ex) when (ex.StatusCode is not StatusCode.Cancelled || !cancellationToken.IsCancellationRequested)
        {
            throw ToGatewayException(ex);
        }
    }

    /// <summary>
    /// Completes once this worker instance has registered: its first stream was welcomed.
    /// </summary>
    public Task WaitUntilRegisteredAsync(CancellationToken cancellationToken) => _registered.Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Sends a worker message that a broker would carry in <paramref name="queue"/>. Completes when the gateway accepted it.
    /// </summary>
    public async Task PublishAsync(string queue, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        if (queue == WorkerConstant.Queues.WorkerRegistration)
        {
            await RegisterAsync(body, cancellationToken);
            return;
        }

        if (_fallback is { } fallback)
        {
            await fallback.PublishAsync(queue, body, cancellationToken);
            return;
        }

        switch (queue)
        {
            case WorkerConstant.Queues.StatusUpdates:
                await PublishStatusAsync(ByteString.CopyFrom(body.Span), cancellationToken);
                break;
            case WorkerConstant.Queues.WorkerHeartbeat:
                await SendAsync(new WorkerFrame { Heartbeat = new JsonMessage { Json = ByteString.CopyFrom(body.Span) } }, cancellationToken);
                break;
            case WorkerConstant.Queues.WorkerLogs:
                await SendAsync(new WorkerFrame { Logs = new JsonMessage { Json = ByteString.CopyFrom(body.Span) } }, cancellationToken);
                break;
            default:
                throw new InvalidOperationException($"Queue '{queue}' is not available over gRPC.");
        }
    }

    private async Task RegisterAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        // A new stream's Hello carries the latest registration.
        _registration = body.ToArray();
        _registrationKnown.TrySetResult();

        EnsureStarted();

        if (_fallback is { } fallback)
        {
            await fallback.PublishAsync(WorkerConstant.Queues.WorkerRegistration, body, cancellationToken);
            _registered.TrySetResult();
            return;
        }

        if (_session is { Live: true })
        {
            await SendAsync(new WorkerFrame { Register = new JsonMessage { Json = ByteString.CopyFrom(body.Span) } }, cancellationToken);
            return;
        }

        // The Hello of the stream that is being opened registers it.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(_requestTimeout);

        try
        {
            await WaitForSessionAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Worker {_options.InstanceId} could not open its gRPC stream to {_settings.Endpoint} in {_requestTimeout.TotalSeconds}s. It keeps trying.");
        }
        catch (IOException) when (_fallback != null)
        {
            // The connection fell back to HTTP while this waited; it registers the instance there.
            try
            {
                await _registered.Task.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException($"Worker {_options.InstanceId} could not register over the HTTP gateway in {_requestTimeout.TotalSeconds}s. It keeps trying.");
            }
        }
    }

    /// <summary>
    /// Sends a status update with the others that are waiting, in one frame. Completes when its batch was accepted.
    /// </summary>
    private async Task PublishStatusAsync(ByteString body, CancellationToken cancellationToken)
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        _statuses.Enqueue((body, sent));

        if (Interlocked.CompareExchange(ref _sendingStatuses, 1, 0) == 0)
            _ = Task.Run(SendStatusesAsync, CancellationToken.None);

        await sent.Task.WaitAsync(cancellationToken);
    }

    private async Task SendStatusesAsync()
    {
        while (true)
        {
            while (!_statuses.IsEmpty)
            {
                var batch = new List<(ByteString Body, TaskCompletionSource Sent)>();

                while (batch.Count < _maxStatusesPerFrame && _statuses.TryDequeue(out var status))
                    batch.Add(status);

                try
                {
                    var frame = new StatusBatch();

                    frame.Json.AddRange(batch.Select(b => b.Body));

                    await SendAsync(new WorkerFrame { Statuses = frame }, CancellationToken.None);

                    foreach (var (_, sent) in batch)
                        sent.TrySetResult();
                }
                catch (Exception ex)
                {
                    foreach (var (_, sent) in batch)
                        sent.TrySetException(ex);
                }
            }

            Interlocked.Exchange(ref _sendingStatuses, 0);

            // An update queued after the check above and before the reset has nobody else to send it.
            if (_statuses.IsEmpty || Interlocked.CompareExchange(ref _sendingStatuses, 1, 0) != 0)
                return;
        }
    }

    /// <summary>
    /// Renews leases.
    /// </summary>
    public async Task<GatewayRenewResponse> RenewAsync(List<GatewayLease> leases, CancellationToken cancellationToken)
    {
        if (_fallback is { } fallback)
            return await fallback.RenewAsync(leases, cancellationToken);

        var answer = await SendAsync(new WorkerFrame { Renew = leases.ToFrame() }, cancellationToken);

        return answer.Renewed.ToModel();
    }

    /// <summary>
    /// Settles a job, trying again on another stream if the answer is lost.
    /// </summary>
    /// <returns>False if the lease was not held any more.</returns>
    public async Task<bool> SettleAsync(GatewaySettleRequest settlement, CancellationToken cancellationToken)
    {
        settlement.WorkerId = _options.WorkerId;

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (_fallback is { } fallback)
                    return await fallback.SettleAsync(settlement, cancellationToken);

                await SendAsync(new WorkerFrame { Settle = settlement.ToFrame() }, cancellationToken);

                return true;
            }
            catch (WorkerGatewayException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
            {
                return false;
            }
            catch (Exception ex) when (attempt < _settleAttempts && IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                _logger?.Debug(ex, "Settling job message {Id} failed (attempt {Attempt}/{Attempts})", settlement.Id, attempt, _settleAttempts);

                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    /// <summary>
    /// Offers free slots: the gateway may dispatch that many more jobs. Also sends the job types whose limit is reached.
    /// </summary>
    internal void GrantCredits(int credits, IReadOnlyCollection<string> excludedJobTypes)
    {
        lock (_sessionLock)
        {
            _offered.Grant(credits);

            var excludedChanged = excludedJobTypes != null && !excludedJobTypes.SequenceEqual(_excluded, StringComparer.OrdinalIgnoreCase);

            if (excludedChanged)
                _excluded = [.. excludedJobTypes];

            if ((credits > 0 || excludedChanged) && _session is { } session)
            {
                var frame = new Credits { Grant = Math.Max(0, credits) };

                frame.ExcludedJobTypes.AddRange(_excluded);

                // Queued after the Hello of a stream that is being opened, so the gateway counts it on top of the Hello's.
                session.TryWrite(new WorkerFrame { Credits = frame });
            }
        }

        EnsureStarted();
    }

    /// <summary>
    /// Tells the gateway to dispatch no more jobs: the instance is stopping. Settlements and status updates still go through.
    /// </summary>
    internal async Task StopDispatchAsync(CancellationToken cancellationToken)
    {
        _dispatchStopped = true;

        if (_fallback != null || _session is not { Live: true })
            return;

        try
        {
            await SendAsync(new WorkerFrame { Drain = new Drain { Reason = "The worker is stopping." } }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger?.Debug(ex, "Could not tell the gateway that the worker stops");
        }
    }

    /// <summary>
    /// Sends a frame and waits for its answer, opening a stream first if there is none.
    /// </summary>
    /// <exception cref="WorkerGatewayException">The gateway refused the request.</exception>
    /// <exception cref="TimeoutException">No stream or no answer in time.</exception>
    /// <exception cref="IOException">The stream broke before the answer came.</exception>
    private async Task<GatewayFrame> SendAsync(WorkerFrame frame, CancellationToken cancellationToken)
    {
        EnsureStarted();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(_requestTimeout);

        try
        {
            var session = await WaitForSessionAsync(timeout.Token);
            var answer = new TaskCompletionSource<GatewayFrame>(TaskCreationOptions.RunContinuationsAsynchronously);

            frame.Seq = (ulong)Interlocked.Increment(ref _seq);

            session.Pending[frame.Seq] = answer;

            if (!session.TryWrite(frame))
            {
                session.Pending.TryRemove(frame.Seq, out _);

                throw new IOException("The gRPC stream closed before the request could be sent.");
            }

            var response = await answer.Task.WaitAsync(timeout.Token);

            if (response.KindCase == GatewayFrame.KindOneofCase.Ack && !response.Ack.Ok)
                throw ToGatewayException(response.Ack);

            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The gRPC worker gateway did not answer a {frame.KindCase} frame in {_requestTimeout.TotalSeconds}s.");
        }
    }

    private async Task<Session> WaitForSessionAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task ready;

            lock (_sessionLock)
            {
                if (_session is { Live: true } session)
                    return session;

                ready = _sessionReady.Task;
            }

            await ready.WaitAsync(cancellationToken);
        }
    }

    #endregion

    #region Stream

    private void EnsureStarted()
    {
        if (Interlocked.CompareExchange(ref _started, 1, 0) == 0)
            _loop = Task.Run(RunAsync, CancellationToken.None);
    }

    private WorkerGateway.WorkerGatewayClient GetClient()
    {
        if (_client != null)
            return _client;

        lock (_sessionLock)
        {
            if (_client != null)
                return _client;

            var maxMessageBytes = Math.Max(64 * 1024, _settings.MaxMessageBytes);

            _channel = GrpcChannel.ForAddress(GetAuthority(_settings.Endpoint), new GrpcChannelOptions
            {
                HttpHandler = BuildHandler(),
                DisposeHttpClient = _handler == null,
                MaxReceiveMessageSize = maxMessageBytes,
                MaxSendMessageSize = maxMessageBytes,
                // Retries are this class's job: a stream is not retried by the channel anyway.
                MaxRetryAttempts = 0
            });

            _client = new WorkerGateway.WorkerGatewayClient(_channel);

            return _client;
        }
    }

    /// <summary>
    /// The handler: keepalive pings and one connection per stream; a base path in the endpoint (the API behind a path
    /// prefix) is added to every call, which gRPC would otherwise leave out.
    /// </summary>
    private HttpMessageHandler BuildHandler()
    {
        HttpMessageHandler inner = _handler;

        if (inner == null)
        {
            var sockets = new SocketsHttpHandler
            {
                EnableMultipleHttp2Connections = true,
                PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
                // Redirects are refused: they would send the API key to another address.
                AllowAutoRedirect = false
            };

            if (_settings.KeepAlivePingSeconds > 0)
            {
                sockets.KeepAlivePingDelay = TimeSpan.FromSeconds(_settings.KeepAlivePingSeconds);
                sockets.KeepAlivePingTimeout = TimeSpan.FromSeconds(Math.Max(1, _settings.KeepAlivePingTimeoutSeconds));
                sockets.KeepAlivePingPolicy = HttpKeepAlivePingPolicy.WithActiveRequests;
            }

            if (_settings.AcceptAnyServerCertificate)
                sockets.SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true };

            inner = sockets;
        }

        var basePath = new Uri(_settings.Endpoint).AbsolutePath.TrimEnd('/');

        return string.IsNullOrEmpty(basePath) ? inner : new BasePathHandler(basePath) { InnerHandler = inner };
    }

    private static string GetAuthority(string endpoint) => new Uri(endpoint).GetLeftPart(UriPartial.Authority);

    private async Task RunAsync()
    {
        var token = _stop.Token;

        try
        {
            // The Hello needs the registration.
            await _registrationKnown.Task.WaitAsync(token);

            while (!token.IsCancellationRequested)
            {
                if (_fallback != null)
                {
                    await RunFallbackAsync(token);
                    return;
                }

                var delay = TimeSpan.Zero;

                try
                {
                    if (await RunSessionAsync(token) == SessionEnd.Drained)
                        _backoff.Reset();
                    else
                        delay = _backoff.Next();
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    delay = _backoff.Next();

                    if (ShouldFallBack(ex))
                    {
                        _logger?.Warning(ex, "{Endpoint} does not answer gRPC. Worker {InstanceId} uses the HTTP worker gateway instead (Worker:Grpc:FallbackToHttp).", _settings.Endpoint, _options.InstanceId);

                        _fallback = NewFallbackClient();
                        continue;
                    }

                    LogFailure(ex, delay);
                }

                await Task.Delay(delay, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Disposed.
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "The gRPC gateway connection of worker {InstanceId} stopped", _options.InstanceId);
        }
    }

    private void LogFailure(Exception ex, TimeSpan delay)
    {
        if (ex is RpcException { StatusCode: StatusCode.Unauthenticated or StatusCode.PermissionDenied or StatusCode.InvalidArgument } refused)
        {
            // Not transient, but the key or the registration may be fixed without restarting the worker.
            _logger?.Error("The gRPC worker gateway refused worker {InstanceId}: {Status} {Detail}. Trying again in {Delay:F1}s.", _options.InstanceId, refused.StatusCode, refused.Status.Detail, delay.TotalSeconds);
        }
        else
        {
            _logger?.Warning(ex, "The gRPC stream of worker {InstanceId} to {Endpoint} ended. Reconnecting in {Delay:F1}s (attempt {Attempt}).", _options.InstanceId, _settings.Endpoint, delay.TotalSeconds, _backoff.Attempt);
        }
    }

    private enum SessionEnd
    {
        /// <summary>The gateway ended the stream after a Drain (shutdown, maximum age): reconnect at once.</summary>
        Drained,

        /// <summary>The stream ended without a Drain.</summary>
        Broken
    }

    private async Task<SessionEnd> RunSessionAsync(CancellationToken token)
    {
        using var sessionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);

        var session = new Session();

        lock (_sessionLock)
        {
            var hello = new Hello
            {
                RegistrationJson = ByteString.CopyFrom(_registration),
                Credits = _dispatchStopped ? 0 : _offered.Available
            };

            hello.ExcludedJobTypes.AddRange(_excluded);
            hello.RunningOccurrenceIds.AddRange(CancellationListenerService.GetRunningJobs().Take(1000).Select(id => id.ToString()));

            session.TryWrite(new WorkerFrame { Hello = hello });

            // Credits granted from now on follow the Hello on this stream.
            _session = session;
        }

        var drained = false;
        var writing = Task.CompletedTask;

        try
        {
            using var call = GetClient().Connect(_headers, cancellationToken: sessionCancellation.Token);

            writing = WriteLoopAsync(session, call.RequestStream, sessionCancellation.Token);

            var welcomed = false;

            using (var helloTimeout = CancellationTokenSource.CreateLinkedTokenSource(sessionCancellation.Token))
            {
                helloTimeout.CancelAfter(_requestTimeout);

                try
                {
                    welcomed = await call.ResponseStream.MoveNext(helloTimeout.Token) && call.ResponseStream.Current.KindCase == GatewayFrame.KindOneofCase.Welcome;
                }
                catch (RpcException ex) when (ex.StatusCode == StatusCode.Cancelled && helloTimeout.IsCancellationRequested && !sessionCancellation.IsCancellationRequested)
                {
                    throw new TimeoutException($"The gRPC worker gateway did not welcome the worker in {_requestTimeout.TotalSeconds}s.");
                }
            }

            if (!welcomed)
                throw new IOException("The gRPC worker gateway ended the stream without a Welcome.");

            var welcome = call.ResponseStream.Current.Welcome;

            if (welcome.LeaseSeconds > 0)
                _leaseSeconds = welcome.LeaseSeconds;

            lock (_sessionLock)
            {
                session.Live = true;
                _sessionReady.TrySetResult();
            }

            _everWelcomed = true;
            _notGrpcAttempts = 0;
            _backoff.Reset();
            _registered.TrySetResult();

            _logger?.Information("Worker {InstanceId} connected to the gRPC worker gateway at {Endpoint} (lease {LeaseSeconds}s, {Credits} credit(s) offered)", _options.InstanceId, _settings.Endpoint, _leaseSeconds, _offered.Available);

            while (await call.ResponseStream.MoveNext(sessionCancellation.Token))
            {
                var frame = call.ResponseStream.Current;

                switch (frame.KindCase)
                {
                    case GatewayFrame.KindOneofCase.Job:
                        // Not cancelled: the gateway holds the lease for this worker now.
                        _jobs.Writer.TryWrite(new DispatchedJob(frame.Job.ToModel(), _offered.TryTake(1) == 1));
                        break;

                    case GatewayFrame.KindOneofCase.Cancel:
                        foreach (var occurrenceId in frame.Cancel.OccurrenceIds.ToOccurrenceIds())
                        {
                            if (CancellationListenerService.TryCancel(occurrenceId))
                                _logger?.Information("Occurrence {OccurrenceId} was cancelled through the gRPC gateway", occurrenceId);
                        }

                        break;

                    case GatewayFrame.KindOneofCase.Ack:
                        session.Answer(frame.Ack.Seq, frame);
                        break;

                    case GatewayFrame.KindOneofCase.Renewed:
                        session.Answer(frame.Renewed.Seq, frame);
                        break;

                    case GatewayFrame.KindOneofCase.Drain:
                        drained = true;

                        _logger?.Information("The gRPC worker gateway drains the stream of worker {InstanceId}: {Reason}", _options.InstanceId, frame.Drain.Reason);

                        // New requests wait for the next stream; those on their way still get their answers here.
                        lock (_sessionLock)
                        {
                            session.Live = false;
                            _sessionReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        }

                        _ = CloseWhenAnsweredAsync(session, sessionCancellation.Token);
                        break;
                }
            }

            return drained ? SessionEnd.Drained : SessionEnd.Broken;
        }
        catch (RpcException) when (drained)
        {
            return SessionEnd.Drained;
        }
        finally
        {
            await sessionCancellation.CancelAsync();
            await QuietlyAsync(writing);

            lock (_sessionLock)
            {
                if (ReferenceEquals(_session, session))
                    _session = null;

                if (session.Live || _sessionReady.Task.IsCompleted)
                    _sessionReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                session.Live = false;
            }

            // Credits do not outlive the stream on the gateway; the next Hello offers what is still free.
            session.Close(new IOException("The gRPC stream to the worker gateway closed."));
        }
    }

    private static async Task WriteLoopAsync(Session session, IClientStreamWriter<WorkerFrame> requests, CancellationToken cancellationToken)
    {
        await foreach (var frame in session.Outgoing.ReadAllAsync(cancellationToken))
            await requests.WriteAsync(frame, cancellationToken);

        await requests.CompleteAsync();
    }

    /// <summary>
    /// After a Drain: closes the request side once the answers on their way have come, so the gateway ends the call.
    /// </summary>
    private async Task CloseWhenAnsweredAsync(Session session, CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();

        try
        {
            while (!session.Pending.IsEmpty && deadline.Elapsed < _requestTimeout)
                await Task.Delay(50, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The stream has ended anyway.
        }

        session.CompleteWriting();
    }

    private bool ShouldFallBack(Exception exception)
    {
        if (!_settings.FallbackToHttp || _everWelcomed || !IsNotGrpc(exception))
            return false;

        return ++_notGrpcAttempts >= Math.Max(1, _settings.FallbackAfterAttempts);
    }

    /// <summary>
    /// Whether a failure says that the endpoint does not speak gRPC (as opposed to being unreachable).
    /// </summary>
    internal static bool IsNotGrpc(Exception exception)
    {
        if (exception is RpcException rpc)
        {
            if (rpc.StatusCode == StatusCode.Unimplemented)
                return true;

            // "Bad gRPC response. Invalid content-type value: text/html" (an SPA or a proxy page), "HTTP/1.1 required",
            // "Response protocol downgraded to HTTP/1.1".
            var detail = rpc.Status.Detail ?? string.Empty;

            return detail.Contains("Bad gRPC response", StringComparison.OrdinalIgnoreCase)
                   || detail.Contains("HTTP/1.1", StringComparison.OrdinalIgnoreCase)
                   || detail.Contains("HTTP_1_1_REQUIRED", StringComparison.OrdinalIgnoreCase)
                   || (rpc.StatusCode == StatusCode.Internal && rpc.InnerException is HttpRequestException)
                   || (rpc.InnerException != null && IsNotGrpc(rpc.InnerException));
        }

        return exception is HttpProtocolException { ErrorCode: 0xd } // HTTP_1_1_REQUIRED
               || (exception is HttpRequestException { HttpRequestError: HttpRequestError.VersionNegotiationError });
    }

    private WorkerGatewayClient NewFallbackClient()
        => new(FallbackOptions(), _logger, _handler == null ? null : new NonDisposingHandler { InnerHandler = _handler });

    private WorkerOptions FallbackOptions()
    {
        var fallback = new WorkerOptions
        {
            WorkerId = _options.WorkerId,
            MaxParallelJobs = _options.MaxParallelJobs,
            Transport = new WorkerTransportSettings { Type = MessageTransportType.Http },
            Http = new HttpTransportSettings
            {
                BaseUrl = string.IsNullOrWhiteSpace(_settings.FallbackBaseUrl) ? _settings.Endpoint : _settings.FallbackBaseUrl,
                ApiKey = _settings.ApiKey,
                RequestTimeoutSeconds = _settings.RequestTimeoutSeconds
            },
            Heartbeat = _options.Heartbeat
        };

        fallback.SetInstanceId(_options.InstanceId);

        return fallback;
    }

    /// <summary>
    /// The HTTP gateway in place of the stream: long polls for jobs against the offered credits, and for cancellations.
    /// </summary>
    private async Task RunFallbackAsync(CancellationToken token)
    {
        var fallback = _fallback;

        // The registration that was waiting for a stream goes over HTTP now.
        if (_registration is { } registration)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await fallback.PublishAsync(WorkerConstant.Queues.WorkerRegistration, registration, token);
                    _registered.TrySetResult();
                    break;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger?.Warning(ex, "Could not register worker {InstanceId} over the HTTP gateway. Trying again.", _options.InstanceId);
                    await Task.Delay(_backoff.Next(), token);
                }
            }
        }

        // Requests that waited for a stream fail and are sent again over HTTP by their callers.
        lock (_sessionLock)
            _sessionReady.TrySetException(new IOException("The worker uses the HTTP gateway now."));

        await Task.WhenAll(LeaseOverHttpAsync(fallback, token), CancellationsOverHttpAsync(fallback, token));
    }

    private async Task LeaseOverHttpAsync(WorkerGatewayClient fallback, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await _offered.WaitAsync(token);

                if (_dispatchStopped)
                {
                    await Task.Delay(Timeout.Infinite, token);
                }

                var wanted = _offered.TryTake(100);

                if (wanted == 0)
                    continue;

                GatewayLeaseResponse response;

                try
                {
                    response = await fallback.LeaseAsync(wanted, [.. _excluded], token);
                }
                catch
                {
                    _offered.Return(wanted);
                    throw;
                }

                if (response.LeaseSeconds > 0)
                    _leaseSeconds = response.LeaseSeconds;

                _offered.Return(wanted - response.Jobs.Count);

                foreach (var job in response.Jobs)
                    _jobs.Writer.TryWrite(new DispatchedJob(job, true));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger?.Warning(ex, "Worker {InstanceId} could not lease jobs over the HTTP gateway", _options.InstanceId);

                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
    }

    private async Task CancellationsOverHttpAsync(WorkerGatewayClient fallback, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var watch = Stopwatch.StartNew();
                var stopped = 0;

                foreach (var occurrenceId in await fallback.GetCancellationsAsync([.. CancellationListenerService.GetRunningJobs().Take(1000)], 20, token))
                {
                    if (CancellationListenerService.TryCancel(occurrenceId))
                        stopped++;
                }

                if (stopped == 0 && watch.Elapsed < TimeSpan.FromSeconds(1))
                    await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger?.Warning(ex, "Could not ask for cancellations over the HTTP gateway");

                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }
        }
    }

    #endregion

    #region Errors

    /// <summary>
    /// A refused frame as the HTTP gateway would have answered it, so callers handle both transports alike.
    /// </summary>
    internal static WorkerGatewayException ToGatewayException(Ack ack) => new(ack.ErrorCode switch
    {
        "PERMISSION_DENIED" => HttpStatusCode.Forbidden,
        "UNAUTHENTICATED" => HttpStatusCode.Unauthorized,
        "INVALID_ARGUMENT" => HttpStatusCode.BadRequest,
        "FAILED_PRECONDITION" => HttpStatusCode.Conflict,
        "RESOURCE_EXHAUSTED" => HttpStatusCode.TooManyRequests,
        _ => HttpStatusCode.ServiceUnavailable
    }, $"The gRPC worker gateway refused the request ({ack.ErrorCode}): {ack.ErrorMessage}");

    /// <summary>
    /// A failed call as the HTTP gateway would have answered it.
    /// </summary>
    internal static WorkerGatewayException ToGatewayException(RpcException exception) => new(exception.StatusCode switch
    {
        StatusCode.Unauthenticated => HttpStatusCode.Unauthorized,
        StatusCode.PermissionDenied => HttpStatusCode.Forbidden,
        StatusCode.InvalidArgument => HttpStatusCode.BadRequest,
        StatusCode.FailedPrecondition => HttpStatusCode.Conflict,
        StatusCode.Unimplemented => HttpStatusCode.NotFound,
        StatusCode.ResourceExhausted => HttpStatusCode.TooManyRequests,
        StatusCode.DeadlineExceeded => HttpStatusCode.GatewayTimeout,
        _ => HttpStatusCode.ServiceUnavailable
    }, $"The gRPC worker gateway answered {exception.StatusCode}: {exception.Status.Detail}");

    private static bool IsTransient(Exception exception) => exception is IOException or TimeoutException or RpcException
                                                            || exception is WorkerGatewayException { StatusCode: >= HttpStatusCode.InternalServerError or HttpStatusCode.TooManyRequests };

    private static async Task QuietlyAsync(Task task)
    {
        try
        {
            await task;
        }
        catch (Exception)
        {
            // The stream has ended; its own error is what is reported.
        }
    }

    #endregion

    /// <summary>
    /// Releases this user's share; the last one closes the stream.
    /// </summary>
    public void Dispose()
    {
        lock (_sharedLock)
        {
            // A second Dispose of the last user (a using block around an explicit Dispose) does nothing.
            if (_references <= 0 || --_references > 0)
                return;

            if (_shared.TryGetValue(_sharedKey, out var shared) && ReferenceEquals(shared, this))
                _shared.TryRemove(_sharedKey, out _);
        }

        // Closing the request side lets the gateway end the call cleanly; whatever is left is cancelled.
        _session?.CompleteWriting();

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Logged by the loop.
        }

        _stop.Cancel();

        try
        {
            _loop?.Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException)
        {
            // Logged by the loop.
        }

        _jobs.Writer.TryComplete();
        _fallback?.Dispose();
        _channel?.Dispose();
        _stop.Dispose();
    }

    /// <summary>
    /// One stream: its outgoing frames and the requests waiting for answers.
    /// </summary>
    private sealed class Session
    {
        private readonly Channel<WorkerFrame> _outgoing = Channel.CreateUnbounded<WorkerFrame>(new UnboundedChannelOptions { SingleReader = true });

        public ConcurrentDictionary<ulong, TaskCompletionSource<GatewayFrame>> Pending { get; } = new();

        public ChannelReader<WorkerFrame> Outgoing => _outgoing.Reader;

        /// <summary>Welcomed and not drained: new requests may use it.</summary>
        public bool Live { get; set; }

        public bool TryWrite(WorkerFrame frame) => _outgoing.Writer.TryWrite(frame);

        public void CompleteWriting() => _outgoing.Writer.TryComplete();

        public void Answer(ulong seq, GatewayFrame frame)
        {
            if (Pending.TryRemove(seq, out var answer))
                answer.TrySetResult(frame);
        }

        public void Close(Exception reason)
        {
            _outgoing.Writer.TryComplete();

            foreach (var seq in Pending.Keys)
            {
                if (Pending.TryRemove(seq, out var answer))
                    answer.TrySetException(reason);
            }
        }
    }

    /// <summary>
    /// Lets an injected handler (a test server's) be shared by the channel and the fallback client.
    /// </summary>
    private sealed class NonDisposingHandler : DelegatingHandler
    {
        protected override void Dispose(bool disposing)
        {
            // The owner of the inner handler disposes it.
        }
    }

    /// <summary>
    /// Puts the endpoint's base path in front of every call: gRPC calls the authority's root otherwise.
    /// </summary>
    private sealed class BasePathHandler(string basePath) : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;

            request.RequestUri = new UriBuilder(uri) { Path = basePath + uri.AbsolutePath }.Uri;

            return base.SendAsync(request, cancellationToken);
        }
    }
}
