using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Infrastructure.Services.Notifications;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Stays connected to the WebSocket of a <see cref="WebSocketTriggerConfig"/> and hands out the messages that arrive.
/// When the connection drops it connects again, waiting <see cref="WebSocketTriggerConfig.ReconnectMinSeconds"/> at
/// first and twice as long after every failure, up to <see cref="WebSocketTriggerConfig.ReconnectMaxSeconds"/>.
/// </summary>
/// <remarks>
/// A WebSocket has no acknowledgements: messages are kept here until their run is created, and a message given back
/// is handed out again first. Messages that arrive while it is not connected are not seen.
/// </remarks>
internal sealed class WebSocketConsumer : IQueueTriggerConsumer
{
    /// <summary>Largest message read; longer ones are cut.</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    private readonly WebSocketTriggerConfig _config;
    private readonly IReadOnlyDictionary<string, string> _headers;
    private readonly bool _allowPrivate;
    private readonly PushBuffer _buffer;
    private readonly CancellationTokenSource _stop = new();
    private Task _loop;
    private DateTime _connectedAt;

    /// <summary>How many times it connected, the first time included.</summary>
    public int Connects { get; private set; }

    /// <summary>Why the last connection was lost or could not be made; null while it is connected.</summary>
    public string Problem { get; private set; }

    private WebSocketConsumer(WebSocketTriggerConfig config, IReadOnlyDictionary<string, string> headers, bool allowPrivate)
    {
        _config = config;
        _headers = headers;
        _allowPrivate = allowPrivate;
        _buffer = new PushBuffer(Math.Max(100, config.BatchSize * 20), dropWhenFull: true);
    }

    /// <summary>
    /// Connects once, so settings that cannot work fail at once, then keeps the connection.
    /// </summary>
    public static async Task<WebSocketConsumer> CreateAsync(WebSocketTriggerConfig config, IReadOnlyDictionary<string, string> headers, bool allowPrivate, CancellationToken cancellationToken)
    {
        var consumer = new WebSocketConsumer(config, headers, allowPrivate);
        var socket = await consumer.ConnectAsync(cancellationToken);

        consumer._loop = Task.Run(() => consumer.KeepAsync(socket), CancellationToken.None);

        return consumer;
    }

    private async Task<ClientWebSocket> ConnectAsync(CancellationToken cancellationToken)
    {
        var uri = new Uri(_config.Url);

        await TriggerNetwork.ResolveAsync(uri.Host, _allowPrivate, cancellationToken);

        var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(30);

        foreach (var (name, value) in _headers)
            socket.Options.SetRequestHeader(name, value);

        if (_config.Subprotocol != null)
            socket.Options.AddSubProtocol(_config.Subprotocol);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            // Through the guarded handler: the address is checked again where the connection is made.
            using var invoker = new HttpMessageInvoker(OutboundAddressGuard.CreateHandler(_allowPrivate));
            await socket.ConnectAsync(uri, invoker, timeout.Token);

            foreach (var message in _config.InitialMessages ?? [])
                await socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, true, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException || ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            socket.Dispose();

            throw new EventTriggerException(ex is OperationCanceledException
                ? $"The WebSocket at {uri.GetLeftPart(UriPartial.Path)} did not answer within 30 seconds."
                : $"The WebSocket at {uri.GetLeftPart(UriPartial.Path)} cannot be reached: {ex.Message}");
        }
        catch
        {
            socket.Dispose();
            throw;
        }

        Connects++;
        Problem = null;
        _connectedAt = DateTime.UtcNow;

        return socket;
    }

    /// <summary>
    /// Reads until it is stopped, connecting again whenever the connection is lost.
    /// </summary>
    private async Task KeepAsync(ClientWebSocket socket)
    {
        var failures = 0;

        while (!_stop.IsCancellationRequested)
        {
            if (socket == null)
            {
                try
                {
                    socket = await ConnectAsync(_stop.Token);
                    failures = 0;
                }
                catch (EventTriggerException ex)
                {
                    Problem = ex.Message;
                    failures++;

                    if (!await WaitAsync(Backoff(failures, _config.ReconnectMinSeconds, _config.ReconnectMaxSeconds)))
                        break;

                    continue;
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }

            try
            {
                await ReadAsync(socket);
                Problem = $"The WebSocket was closed by the server ({socket.CloseStatus?.ToString() ?? "no status"}{(string.IsNullOrEmpty(socket.CloseStatusDescription) ? string.Empty : $": {socket.CloseStatusDescription}")}).";
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                await CloseAsync(socket);
                socket.Dispose();
                break;
            }
            catch (Exception ex) when (ex is WebSocketException or IOException)
            {
                Problem = $"The WebSocket connection was lost: {ex.Message}";
            }

            socket.Dispose();
            socket = null;
            failures++;

            if (!await WaitAsync(Backoff(failures, _config.ReconnectMinSeconds, _config.ReconnectMaxSeconds)))
                break;
        }

        socket?.Dispose();
        _buffer.Complete();
    }

    /// <summary>
    /// How long to wait before the <paramref name="failures"/>th reconnect: doubled every time, with a little jitter.
    /// </summary>
    public static TimeSpan Backoff(int failures, int minSeconds, int maxSeconds)
    {
        var seconds = Math.Min(maxSeconds, minSeconds * Math.Pow(2, Math.Clamp(failures - 1, 0, 20)));

        return TimeSpan.FromSeconds(seconds * (0.8 + Random.Shared.NextDouble() * 0.2));
    }

    private async Task<bool> WaitAsync(TimeSpan delay)
    {
        try
        {
            await Task.Delay(delay, _stop.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task ReadAsync(ClientWebSocket socket)
    {
        var chunk = new byte[16 * 1024];

        while (socket.State == WebSocketState.Open)
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(chunk, _stop.Token);

                if (result.MessageType == WebSocketMessageType.Close)
                    return;

                if (message.Length < MaxMessageBytes)
                    message.Write(chunk, 0, (int)Math.Min(result.Count, MaxMessageBytes - message.Length));
            }
            while (!result.EndOfMessage);

            var body = message.ToArray();

            await _buffer.WriteAsync(new QueueMessage(null, body, [], null)
            {
                Event = new JsonObject
                {
                    ["body"] = result.MessageType == WebSocketMessageType.Binary ? Convert.ToBase64String(body) : QueueConsumerFactory.Body(body, _config.BodyFormat),
                    ["binary"] = result.MessageType == WebSocketMessageType.Binary,
                    ["url"] = _config.Url,
                    ["connectedAt"] = _connectedAt,
                }
            }, _stop.Token);
        }
    }

    private static async Task CloseAsync(ClientWebSocket socket)
    {
        if (socket.State != WebSocketState.Open)
            return;

        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Trigger stopped", timeout.Token);
        }
        catch (Exception)
        {
            // Closing only.
        }
    }

    public Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken) => _buffer.ReceiveAsync(max, wait, cancellationToken);

    public Task AckAsync(QueueMessage message, CancellationToken cancellationToken) => Task.CompletedTask;

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        _buffer.GiveBack(message);
        return Task.CompletedTask;
    }

    public Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
        => Task.FromResult<(string, IReadOnlyList<QueueMessage>)>(($"Connected to {new Uri(_config.Url).GetLeftPart(UriPartial.Path)}{(_config.InitialMessages.Count > 0 ? $" and sent {_config.InitialMessages.Count} message(s)" : string.Empty)}. Messages that arrive start runs; a WebSocket has no acknowledgements.", []));

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();

        if (_loop != null)
        {
            try
            {
                await _loop.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception)
            {
                // Stopping.
            }
        }

        _stop.Dispose();
    }
}
