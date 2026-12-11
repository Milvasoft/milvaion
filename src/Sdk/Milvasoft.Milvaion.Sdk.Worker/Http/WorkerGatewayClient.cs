using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Kafka;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.Http;

/// <summary>
/// The gateway refused a request.
/// </summary>
public sealed class WorkerGatewayException(HttpStatusCode statusCode, string message) : Exception(message)
{
    /// <summary>
    /// Status code of the answer.
    /// </summary>
    public HttpStatusCode StatusCode { get; } = statusCode;
}

/// <summary>
/// Talks to the API's <c>/worker-gateway</c>.
/// </summary>
public sealed class WorkerGatewayClient : IWorkerGateway
{
    private const int _attempts = 3;
    private const int _maxStatusesPerRequest = 500;

    private readonly HttpClient _client;
    private readonly WorkerOptions _options;
    private readonly IMilvaLogger _logger;
    private readonly TimeSpan _requestTimeout;

    // Shared by every client of one worker instance: each publisher has its own client, and the registration goes through
    // one of them while the consumer and the cancellation listener wait on another.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _registrations = new();

    private readonly TaskCompletionSource _registered;

    // Status updates wait here while a batch is on its way, and go out together with the next one.
    private readonly System.Collections.Concurrent.ConcurrentQueue<(ReadOnlyMemory<byte> Body, TaskCompletionSource Sent)> _statuses = new();
    private int _sendingStatuses;

    /// <summary>
    /// Initializes a new instance of the <see cref="WorkerGatewayClient"/> class.
    /// </summary>
    public WorkerGatewayClient(WorkerOptions options, IMilvaLogger logger, HttpMessageHandler handler = null)
    {
        var settings = (options.Http ?? new HttpTransportSettings()).Validate();

        _options = options;
        _logger = logger;
        _requestTimeout = TimeSpan.FromSeconds(Math.Max(1, settings.RequestTimeoutSeconds));

        // Redirects are refused: they would send the API key to another address.
        _client = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false })
        {
            BaseAddress = new Uri($"{settings.BaseUrl.TrimEnd('/')}/api/v1/worker-gateway/"),
            Timeout = Timeout.InfiniteTimeSpan
        };

        _client.DefaultRequestHeaders.Add("X-ApiKey", settings.ApiKey);

        _registered = _registrations.GetOrAdd($"{settings.BaseUrl.TrimEnd('/')}|{options.WorkerId}|{options.InstanceId}",
                                              _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    /// <inheritdoc/>
    string IWorkerGateway.Address => _client.BaseAddress?.GetLeftPart(UriPartial.Authority);

    /// <summary>
    /// How long a lease request waits for a job.
    /// </summary>
    public int LeaseWaitSeconds => Math.Clamp(_options.Http.LeaseWaitSeconds, 0, 30);

    /// <summary>
    /// Checks that the gateway answers and accepts the key.
    /// </summary>
    public async Task PingAsync(CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "ping");

        await SendAsync(request, TimeSpan.Zero, cancellationToken);
    }

    /// <summary>
    /// Completes once this worker instance has registered, through any client. The gateway refuses leases and cancellation
    /// requests of a worker its key has not registered.
    /// </summary>
    public Task WaitUntilRegisteredAsync(CancellationToken cancellationToken) => _registered.Task.WaitAsync(cancellationToken);

    /// <summary>
    /// Sends a worker message that a broker would carry in <paramref name="queue"/>.
    /// </summary>
    public async Task PublishAsync(string queue, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        if (queue == WorkerConstant.Queues.StatusUpdates)
        {
            await PublishStatusAsync(body, cancellationToken);

            return;
        }

        var path = queue switch
        {
            WorkerConstant.Queues.WorkerRegistration => "register",
            WorkerConstant.Queues.WorkerHeartbeat => "heartbeat",
            WorkerConstant.Queues.StatusUpdates => "status",
            WorkerConstant.Queues.WorkerLogs => $"logs?workerId={Uri.EscapeDataString(_options.WorkerId)}",
            _ => throw new InvalidOperationException($"Queue '{queue}' is not available over HTTP.")
        };

        // A late heartbeat is worthless, the next one replaces it.
        await PostWithRetryAsync(path, body, queue == WorkerConstant.Queues.WorkerHeartbeat ? 1 : _attempts, cancellationToken);

        if (queue == WorkerConstant.Queues.WorkerRegistration)
            _registered.TrySetResult();
    }

    /// <summary>
    /// Sends one event of an external scheduler (Quartz, Hangfire) to the gateway, which queues it for the API's external
    /// job tracker. One attempt: the caller keeps the event and tries again.
    /// </summary>
    public async Task PublishExternalAsync(string queue, ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
    {
        var path = queue switch
        {
            WorkerConstant.Queues.ExternalJobRegistration => "external/registrations",
            WorkerConstant.Queues.ExternalJobOccurrence => "external/occurrences",
            _ => throw new InvalidOperationException($"Queue '{queue}' is not an external scheduler queue.")
        };

        // The gateway takes a list of events.
        var list = new byte[body.Length + 2];

        list[0] = (byte)'[';
        body.Span.CopyTo(list.AsSpan(1));
        list[^1] = (byte)']';

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent(list) };

        await SendAsync(request, TimeSpan.Zero, cancellationToken);
    }

    /// <summary>
    /// Sends a status update with the others that are waiting, in one request. Completes when its batch was accepted.
    /// </summary>
    private async Task PublishStatusAsync(ReadOnlyMemory<byte> body, CancellationToken cancellationToken)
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
                var batch = new List<(ReadOnlyMemory<byte> Body, TaskCompletionSource Sent)>();

                while (batch.Count < _maxStatusesPerRequest && _statuses.TryDequeue(out var status))
                    batch.Add(status);

                try
                {
                    // The bodies are JSON objects already; the request is their array.
                    var array = new MemoryStream();

                    array.WriteByte((byte)'[');

                    for (var i = 0; i < batch.Count; i++)
                    {
                        if (i > 0)
                            array.WriteByte((byte)',');

                        array.Write(batch[i].Body.Span);
                    }

                    array.WriteByte((byte)']');

                    await PostWithRetryAsync("status/batch", array.ToArray(), _attempts, CancellationToken.None);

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
    /// Asks for jobs.
    /// </summary>
    public Task<GatewayLeaseResponse> LeaseAsync(int maxJobs, List<string> excludedJobTypes, CancellationToken cancellationToken)
        => PostAsync<GatewayLeaseResponse>("lease", new GatewayLeaseRequest
        {
            WorkerId = _options.WorkerId,
            InstanceId = _options.InstanceId,
            MaxJobs = maxJobs,
            WaitSeconds = LeaseWaitSeconds,
            ExcludedJobTypes = excludedJobTypes
        }, TimeSpan.FromSeconds(LeaseWaitSeconds), cancellationToken);

    /// <summary>
    /// Renews leases.
    /// </summary>
    /// <returns>How many were still held.</returns>
    public async Task<GatewayRenewResponse> RenewAsync(List<GatewayLease> leases, CancellationToken cancellationToken)
    {
        var response = await PostAsync<GatewayRenewResponse>("renew", new GatewayRenewRequest { WorkerId = _options.WorkerId, Leases = leases }, TimeSpan.Zero, cancellationToken);

        // An older API leaves the list out.
        response.Lost ??= [];

        return response;
    }

    /// <summary>
    /// Settles a job.
    /// </summary>
    /// <returns>False if the lease was not held any more.</returns>
    public async Task<bool> SettleAsync(GatewaySettleRequest settlement, CancellationToken cancellationToken)
    {
        settlement.WorkerId = _options.WorkerId;

        try
        {
            await PostWithRetryAsync("settle", JsonSerializer.SerializeToUtf8Bytes(settlement, GatewayJson.Options), _attempts, cancellationToken);

            return true;
        }
        catch (WorkerGatewayException ex) when (ex.StatusCode == HttpStatusCode.Conflict)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits for cancellations.
    /// </summary>
    public async Task<List<Guid>> GetCancellationsAsync(List<Guid> occurrenceIds, int waitSeconds, CancellationToken cancellationToken)
        => (await PostAsync<GatewayCancellationResponse>("cancellations", new GatewayCancellationRequest
        {
            WorkerId = _options.WorkerId,
            OccurrenceIds = occurrenceIds,
            WaitSeconds = waitSeconds
        }, TimeSpan.FromSeconds(waitSeconds), cancellationToken)).OccurrenceIds;

    private async Task<T> PostAsync<T>(string path, object body, TimeSpan wait, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent(JsonSerializer.SerializeToUtf8Bytes(body, GatewayJson.Options)) };

        return JsonSerializer.Deserialize<T>(await SendAsync(request, wait, cancellationToken), GatewayJson.Options);
    }

    private async Task PostWithRetryAsync(string path, ReadOnlyMemory<byte> body, int attempts, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent(body) };

                await SendAsync(request, TimeSpan.Zero, cancellationToken);

                return;
            }
            catch (Exception ex) when (attempt < attempts && IsTransient(ex) && !cancellationToken.IsCancellationRequested)
            {
                _logger?.Debug(ex, "Gateway request {Path} failed (attempt {Attempt}/{Attempts})", path, attempt, attempts);

                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    private async Task<byte[]> SendAsync(HttpRequestMessage request, TimeSpan wait, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(wait + _requestTimeout);

        try
        {
            using var response = await _client.SendAsync(request, timeout.Token);

            var content = await response.Content.ReadAsByteArrayAsync(timeout.Token);

            if (!response.IsSuccessStatusCode)
                throw new WorkerGatewayException(response.StatusCode, $"The worker gateway answered {(int)response.StatusCode} to {request.RequestUri?.OriginalString}: {ReadMessage(content)}");

            return content;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The worker gateway did not answer {request.RequestUri?.OriginalString} in time.", ex);
        }
    }

    private static bool IsTransient(Exception exception) => exception is HttpRequestException or TimeoutException or IOException
                                                            || exception is WorkerGatewayException { StatusCode: >= HttpStatusCode.InternalServerError or HttpStatusCode.TooManyRequests };

    private static string ReadMessage(byte[] content)
    {
        try
        {
            using var document = JsonDocument.Parse(content);

            return document.RootElement.TryGetProperty("message", out var message) ? message.GetString() : string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private static ReadOnlyMemoryContent JsonContent(ReadOnlyMemory<byte> body)
        => new(body) { Headers = { ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" } } };

    /// <inheritdoc/>
    public void Dispose() => _client.Dispose();
}

/// <summary>
/// Sends worker → API traffic to the gateway.
/// </summary>
internal sealed class HttpQueuePublisher(WorkerGatewayClient client) : IQueuePublisher
{
    public Task PublishAsync(string queue, ReadOnlyMemory<byte> body, bool persistent, string key, CancellationToken cancellationToken)
        => client.PublishAsync(queue, body, cancellationToken);

    public ValueTask DisposeAsync()
    {
        client.Dispose();

        return ValueTask.CompletedTask;
    }
}
