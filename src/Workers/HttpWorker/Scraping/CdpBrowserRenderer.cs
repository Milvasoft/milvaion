using HttpWorker.Options;
using HttpWorker.Security;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HttpWorker.Scraping;

/// <summary>
/// A page as the browser left it after its JavaScript ran.
/// </summary>
public sealed record RenderedPage(string Html, string FinalUrl, int? Status);

/// <summary>
/// What a page needs from the browser.
/// </summary>
public sealed record RenderRequest(string Url, IReadOnlyDictionary<string, string> Headers, string UserAgent, TimeSpan Timeout, ScrapeBrowserOptions Options, string Endpoint = null);

/// <summary>
/// Loads pages in a headless browser.
/// </summary>
public interface IPageRenderer
{
    /// <summary>Whether a browser is configured on this worker.</summary>
    bool IsConfigured { get; }

    /// <summary>Loads the page and returns its HTML once rendered.</summary>
    Task<RenderedPage> RenderAsync(RenderRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// Thrown when the browser cannot load a page.
/// </summary>
public sealed class BrowserRenderException(string message, bool retryable, Exception inner = null) : Exception(message, inner)
{
    /// <summary>Whether another attempt may succeed.</summary>
    public bool Retryable { get; } = retryable;
}

/// <summary>
/// Drives a Chrome or Chromium over the Chrome DevTools Protocol (for example the chromedp/headless-shell image).
/// Every page gets its own browser context, so cookies and storage never leak between jobs. Every request the page
/// makes is checked against <see cref="HttpTargetPolicy"/> first, the same rules the HTTP requests of this worker follow.
/// </summary>
public sealed class CdpBrowserRenderer : IPageRenderer, IDisposable
{
    private static readonly HashSet<string> _mediaTypes = new(StringComparer.OrdinalIgnoreCase) { "Image", "Media", "Font" };

    private readonly HttpWorkerBrowserOptions _options;
    private readonly HttpTargetPolicy _policy;
    private readonly SemaphoreSlim _pages;
    private readonly HttpClient _discovery = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>
    /// Creates the renderer.
    /// </summary>
    public CdpBrowserRenderer(IOptions<HttpWorkerOptions> options, HttpTargetPolicy policy)
    {
        _options = options.Value.Browser ?? new HttpWorkerBrowserOptions();
        _policy = policy;
        _pages = new SemaphoreSlim(Math.Max(1, _options.MaxConcurrentPages));
    }

    /// <inheritdoc/>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.Endpoint);

    /// <inheritdoc/>
    public void Dispose()
    {
        _pages.Dispose();
        _discovery.Dispose();
    }

    /// <inheritdoc/>
    public async Task<RenderedPage> RenderAsync(RenderRequest request, CancellationToken cancellationToken)
    {
        // The job's own browser (checked against HttpWorker:Browser:AllowedEndpoints by the job), else the worker's
        var endpoint = string.IsNullOrWhiteSpace(request.Endpoint) ? _options.Endpoint : request.Endpoint.Trim();

        if (string.IsNullOrWhiteSpace(endpoint))
            throw new BrowserRenderException("No browser is configured on this worker (HttpWorker:Browser:Endpoint).", false);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(request.Timeout);

        if (!await _pages.WaitAsync(request.Timeout, cancellationToken))
            throw new BrowserRenderException("All browser pages of this worker stayed busy.", true);

        try
        {
            var socketUrl = await DiscoverAsync(endpoint, timeout.Token);

            await using var session = await CdpConnection.OpenAsync(socketUrl, timeout.Token);

            return await RenderInContextAsync(session, request, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new BrowserRenderException($"The page did not finish loading within {request.Timeout.TotalSeconds:0} seconds.", true);
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException)
        {
            throw new BrowserRenderException($"The browser at {endpoint} could not be reached: {ex.Message}", true, ex);
        }
        finally
        {
            _pages.Release();
        }
    }

    private async Task<RenderedPage> RenderInContextAsync(CdpConnection cdp, RenderRequest request, CancellationToken token)
    {
        var context = (await cdp.SendAsync("Target.createBrowserContext", new JsonObject { ["disposeOnDetach"] = true }, null, token))?["browserContextId"]?.GetValue<string>();

        try
        {
            var targetId = (await cdp.SendAsync("Target.createTarget", new JsonObject { ["url"] = "about:blank", ["browserContextId"] = context }, null, token))?["targetId"]?.GetValue<string>();
            var sessionId = (await cdp.SendAsync("Target.attachToTarget", new JsonObject { ["targetId"] = targetId, ["flatten"] = true }, null, token))?["sessionId"]?.GetValue<string>();

            var loadMedia = request.Options?.LoadMedia == true;
            int? status = null;
            string mainFrame = null;
            var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocked = new ConcurrentBag<string>();

            cdp.OnEvent = (method, parameters, eventSession) =>
            {
                if (eventSession != sessionId)
                    return;

                switch (method)
                {
                    case "Fetch.requestPaused":
                        _ = DecideAsync(cdp, sessionId, parameters, loadMedia, blocked, token);
                        break;
                    case "Network.responseReceived":
                        var isDocument = (parameters?["type"])?.GetValue<string>() == "Document";
                        var frame = (parameters?["frameId"])?.GetValue<string>();

                        if (isDocument && status == null && (mainFrame == null || frame == mainFrame))
                            status = (parameters["response"]?["status"])?.GetValue<int>();

                        break;
                    case "Page.loadEventFired":
                        loaded.TrySetResult();
                        break;
                }
            };

            await cdp.SendAsync("Fetch.enable", new JsonObject { ["patterns"] = new JsonArray(new JsonObject { ["urlPattern"] = "*", ["requestStage"] = "Request" }) }, sessionId, token);
            await cdp.SendAsync("Network.enable", new JsonObject(), sessionId, token);
            await cdp.SendAsync("Page.enable", new JsonObject(), sessionId, token);

            if (!string.IsNullOrEmpty(request.UserAgent))
                await cdp.SendAsync("Network.setUserAgentOverride", new JsonObject { ["userAgent"] = request.UserAgent }, sessionId, token);

            var headers = new JsonObject();

            foreach (var (name, value) in request.Headers ?? new Dictionary<string, string>())
            {
                // The browser sets these itself; Chrome refuses an override.
                if (!name.Equals("User-Agent", StringComparison.OrdinalIgnoreCase) && !name.Equals("Host", StringComparison.OrdinalIgnoreCase))
                    headers[name] = value;
            }

            if (headers.Count > 0)
                await cdp.SendAsync("Network.setExtraHTTPHeaders", new JsonObject { ["headers"] = headers }, sessionId, token);

            var navigation = await cdp.SendAsync("Page.navigate", new JsonObject { ["url"] = request.Url }, sessionId, token);
            mainFrame = navigation?["frameId"]?.GetValue<string>();

            if (navigation?["errorText"]?.GetValue<string>() is { Length: > 0 } error)
            {
                var blockedNote = blocked.IsEmpty ? "" : $" Blocked by the worker's target rules: {string.Join(", ", blocked.Distinct().Take(3))}.";

                throw new BrowserRenderException($"The browser could not open {request.Url}: {error}.{blockedNote}", blocked.IsEmpty && error != "net::ERR_NAME_NOT_RESOLVED");
            }

            await loaded.Task.WaitAsync(token);

            var browserOptions = request.Options ?? new ScrapeBrowserOptions();

            if (!string.IsNullOrWhiteSpace(browserOptions.WaitForSelector))
                await WaitForSelectorAsync(cdp, sessionId, browserOptions.WaitForSelector, token);

            for (var i = 0; i < Math.Clamp(browserOptions.Scrolls, 0, 50); i++)
            {
                await EvaluateAsync(cdp, sessionId, "window.scrollTo(0, document.documentElement.scrollHeight)", token);
                await Task.Delay(800, token);
            }

            if (browserOptions.WaitMs > 0)
                await Task.Delay(Math.Min(browserOptions.WaitMs, 60_000), token);

            var html = (await EvaluateAsync(cdp, sessionId, "document.documentElement ? document.documentElement.outerHTML : ''", token))?.GetValue<string>() ?? "";
            var finalUrl = (await EvaluateAsync(cdp, sessionId, "location.href", token))?.GetValue<string>() ?? request.Url;

            return new RenderedPage(html, finalUrl, status);
        }
        finally
        {
            if (context != null)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await cdp.SendAsync("Target.disposeBrowserContext", new JsonObject { ["browserContextId"] = context }, null, cleanup.Token);
                }
                catch (Exception)
                {
                    // The context goes away with the connection anyway (disposeOnDetach).
                }
            }
        }
    }

    private async Task DecideAsync(CdpConnection cdp, string sessionId, JsonNode parameters, bool loadMedia, ConcurrentBag<string> blocked, CancellationToken token)
    {
        var requestId = parameters?["requestId"]?.GetValue<string>();

        try
        {
            var url = parameters?["request"]?["url"]?.GetValue<string>();
            var type = parameters?["resourceType"]?.GetValue<string>();
            var allowed = true;

            if (!loadMedia && _mediaTypes.Contains(type ?? ""))
            {
                allowed = false;
            }
            else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == "ws" || uri.Scheme == "wss"))
            {
                if (!await _policy.IsUrlAllowedAsync(uri, token))
                {
                    allowed = false;
                    blocked.Add(uri.IdnHost);
                }
            }
            else if (uri == null || uri.Scheme is "file" or "ftp" or "chrome" or "chrome-extension")
            {
                allowed = false;
            }

            if (allowed)
                await cdp.SendAsync("Fetch.continueRequest", new JsonObject { ["requestId"] = requestId }, sessionId, token);
            else
                await cdp.SendAsync("Fetch.failRequest", new JsonObject { ["requestId"] = requestId, ["errorReason"] = "BlockedByClient" }, sessionId, token);
        }
        catch (Exception)
        {
            // The page may already be gone; a request left paused ends with it.
        }
    }

    private static async Task WaitForSelectorAsync(CdpConnection cdp, string sessionId, string selector, CancellationToken token)
    {
        var script = $"(() => {{ try {{ return !!document.querySelector({JsonSerializer.Serialize(selector)}); }} catch (e) {{ return 'invalid'; }} }})()";

        while (true)
        {
            var found = await EvaluateAsync(cdp, sessionId, script, token);

            if (found is JsonValue value && value.GetValueKind() == JsonValueKind.String)
                throw new FormatException($"'{selector}' is not a valid CSS selector.");

            if (found is JsonValue present && present.GetValueKind() == JsonValueKind.True)
                return;

            await Task.Delay(250, token);
        }
    }

    private static async Task<JsonNode> EvaluateAsync(CdpConnection cdp, string sessionId, string expression, CancellationToken token)
    {
        var result = await cdp.SendAsync("Runtime.evaluate", new JsonObject { ["expression"] = expression, ["returnByValue"] = true, ["awaitPromise"] = true }, sessionId, token);

        if (result?["exceptionDetails"] is { } exception)
            throw new BrowserRenderException($"A script in the page failed: {exception["text"]?.GetValue<string>()}", false);

        return result?["result"]?["value"]?.DeepClone();
    }

    /// <summary>
    /// The browser's WebSocket URL. Chrome answers /json/version only to a Host header that is an IP address or
    /// localhost, so a host name such as a compose service is resolved first.
    /// </summary>
    private async Task<Uri> DiscoverAsync(string browser, CancellationToken token)
    {
        var endpoint = new Uri(browser.TrimEnd('/') + "/");

        if (endpoint.Scheme is "ws" or "wss")
            return endpoint;

        var host = endpoint.Host;

        if (!IPAddress.TryParse(host, out _) && !host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            var addresses = await Dns.GetHostAddressesAsync(host, token);
            var address = addresses.FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? addresses.FirstOrDefault()
                          ?? throw new BrowserRenderException($"The browser host '{host}' does not resolve.", true);

            host = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? $"[{address}]" : address.ToString();
        }

        var builder = new UriBuilder(endpoint) { Host = host, Path = "/json/version" };
        var version = JsonNode.Parse(await _discovery.GetStringAsync(builder.Uri, token));
        var socket = version?["webSocketDebuggerUrl"]?.GetValue<string>() ?? throw new BrowserRenderException("The browser did not report a DevTools WebSocket URL.", false);

        // The browser names itself as it sees itself (often 127.0.0.1 or 0.0.0.0); reach it where it was found.
        return new UriBuilder(new Uri(socket)) { Host = host.Trim('[', ']'), Port = endpoint.Port }.Uri;
    }

    /// <summary>
    /// One DevTools WebSocket: commands with ids, answers matched back, events handed to <see cref="OnEvent"/>.
    /// </summary>
    private sealed class CdpConnection : IAsyncDisposable
    {
        private readonly ClientWebSocket _socket;
        private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonNode>> _pending = new();
        private readonly SemaphoreSlim _send = new(1, 1);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _receive;
        private int _nextId;

        private CdpConnection(ClientWebSocket socket)
        {
            _socket = socket;
            _receive = Task.Run(ReceiveAsync);
        }

        public Action<string, JsonNode, string> OnEvent { get; set; }

        public static async Task<CdpConnection> OpenAsync(Uri url, CancellationToken token)
        {
            var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

            try
            {
                await socket.ConnectAsync(url, token);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            return new CdpConnection(socket);
        }

        public async Task<JsonNode> SendAsync(string method, JsonObject parameters, string sessionId, CancellationToken token)
        {
            var id = Interlocked.Increment(ref _nextId);
            var answer = new TaskCompletionSource<JsonNode>(TaskCreationOptions.RunContinuationsAsynchronously);

            _pending[id] = answer;

            var message = new JsonObject { ["id"] = id, ["method"] = method, ["params"] = parameters ?? new JsonObject() };

            if (sessionId != null)
                message["sessionId"] = sessionId;

            var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());

            await _send.WaitAsync(token);

            try
            {
                await _socket.SendAsync(bytes, WebSocketMessageType.Text, true, token);
            }
            finally
            {
                _send.Release();
            }

            try
            {
                return await answer.Task.WaitAsync(token);
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private async Task ReceiveAsync()
        {
            var buffer = new byte[64 * 1024];
            using var message = new MemoryStream();

            try
            {
                while (_socket.State == WebSocketState.Open && !_stop.IsCancellationRequested)
                {
                    message.SetLength(0);
                    WebSocketReceiveResult result;

                    do
                    {
                        result = await _socket.ReceiveAsync(buffer, _stop.Token);

                        if (result.MessageType == WebSocketMessageType.Close)
                            return;

                        message.Write(buffer, 0, result.Count);
                    }
                    while (!result.EndOfMessage);

                    var node = JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length));

                    if (node?["id"] is { } idNode)
                    {
                        if (_pending.TryGetValue(idNode.GetValue<int>(), out var answer))
                        {
                            if (node["error"] is { } error)
                                answer.TrySetException(new BrowserRenderException($"The browser refused {error["message"]?.GetValue<string>()}", false));
                            else
                                answer.TrySetResult(node["result"]);
                        }
                    }
                    else if (node?["method"]?.GetValue<string>() is { } method)
                    {
                        OnEvent?.Invoke(method, node["params"], node["sessionId"]?.GetValue<string>());
                    }
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
            {
                // Closing, or the browser went away.
            }
            finally
            {
                foreach (var pending in _pending.Values)
                    pending.TrySetException(new WebSocketException("The browser connection closed."));
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();

            try
            {
                if (_socket.State == WebSocketState.Open)
                {
                    using var close = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, close.Token);
                }
            }
            catch (Exception)
            {
                // Best effort.
            }

            try
            {
                await _receive;
            }
            catch (Exception)
            {
                // Already reported to the pending commands.
            }

            _socket.Dispose();
            _send.Dispose();
            _stop.Dispose();
        }
    }
}
