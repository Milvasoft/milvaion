using AngleSharp.Dom;
using HttpWorker.Options;
using HttpWorker.Scraping;
using HttpWorker.Security;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HttpWorker.Jobs;

/// <summary>
/// Reads a web page into JSON: values by CSS selector, lists of repeating elements, next pages, the page's metadata
/// and its readable text. Plain HTTP by default; a headless browser for pages that build themselves with JavaScript.
/// </summary>
public class WebScrapeJob(IHttpClientFactory httpClientFactory, HttpTargetPolicy targetPolicy, IPageRenderer renderer, IOptions<HttpWorkerOptions> options) : IAsyncJobWithResult<WebScrapeJobData, string>
{
    /// <summary>
    /// The user agent of a current desktop Chrome. Many sites refuse or simplify pages for unknown clients.
    /// </summary>
    public const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Safari/537.36";

    private const int _maxPages = 100;
    private const int _maxAttempts = 10;

    private static readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = false };

    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;
    private readonly HttpTargetPolicy _targetPolicy = targetPolicy;
    private readonly IPageRenderer _renderer = renderer;
    private readonly HttpWorkerOptions _options = options.Value;

    /// <summary>
    /// The wait before attempt <paramref name="attempt"/>+1; tests shorten it.
    /// </summary>
    public Func<int, TimeSpan> Backoff { get; set; } = attempt => TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt)));

    /// <inheritdoc/>
    public async Task<string> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<WebScrapeJobData>() ?? throw new PermanentJobException("WebScrapeJobData is required but was null");
        var token = context.CancellationToken;

        if (!Uri.TryCreate(data.Url?.Trim(), UriKind.Absolute, out var start) || (start.Scheme != Uri.UriSchemeHttp && start.Scheme != Uri.UriSchemeHttps))
            throw new PermanentJobException($"'{data.Url}' is not an http or https URL.");

        var browserEndpoint = ResolveBrowserEndpoint(data);
        var hasBrowser = browserEndpoint != null || _renderer.IsConfigured;

        if (data.Render == ScrapeRenderMode.Browser && !hasBrowser)
            throw new PermanentJobException("Render is Browser, but no browser is configured on this worker (HttpWorker:Browser:Endpoint) and the job names none (browserEndpoint).");

        _targetPolicy.EnsureUrlAllowed(start.ToString());

        var useBrowser = data.Render == ScrapeRenderMode.Browser;
        var maxPages = data.Pagination == null ? 1 : Math.Clamp(data.Pagination.MaxPages, 1, _maxPages);
        var itemLimit = data.Items?.Limit > 0 ? data.Items.Limit : int.MaxValue;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var items = new JsonArray();
        var pages = new JsonArray();

        JsonObject fields = null, metadata = null;
        string text = null, html = null, finalUrl = null;
        int? status = null;
        var url = start.ToString();

        context.LogInformation($"Scraping {HttpRequestSenderJob.Describe(null, url)} ({data.Render}, up to {maxPages} page(s))");

        try
        {
            for (var pageNumber = 1; pageNumber <= maxPages && url != null; pageNumber++)
            {
                visited.Add(Normalize(url));

                var page = await LoadAsync(url, data, useBrowser, context, token);

                if (pageNumber == 1)
                {
                    // Auto: what the server sent may be an empty shell that JavaScript fills in later
                    if (data.Render == ScrapeRenderMode.Auto && !useBrowser && hasBrowser && LooksIncomplete(page, data))
                    {
                        context.LogInformation("Required data is missing from the plain HTML; loading the page in the browser");
                        useBrowser = true;
                        page.Document.Dispose();
                        page = await LoadAsync(url, data, true, context, token);
                    }

                    finalUrl = page.FinalUrl;
                    status = page.Status;
                    fields = HtmlExtractor.ReadFields(page.Document, data.Fields, page.BaseUri);

                    if (data.IncludeMetadata)
                        metadata = HtmlExtractor.ReadMetadata(page.Document, page.BaseUri);

                    if (data.IncludeText)
                        text = Truncate(HtmlExtractor.ReadableText(page.Document), data.MaxContentLength);

                    if (data.IncludeHtml)
                        html = Truncate(page.Document.DocumentElement?.OuterHtml ?? "", data.MaxContentLength);
                }

                var found = HtmlExtractor.ReadItems(page.Document, data.Items, page.BaseUri);

                foreach (var item in found.Take(itemLimit - items.Count))
                    items.Add(item);

                pages.Add(new JsonObject { ["url"] = page.FinalUrl, ["status"] = page.Status, ["items"] = found.Count, ["renderedWith"] = page.RenderedWith });
                context.LogInformation($"Page {pageNumber}: {found.Count} item(s), status {page.Status?.ToString() ?? "-"}, {page.RenderedWith}");

                var next = data.Pagination == null || items.Count >= itemLimit ? null : HtmlExtractor.NextPage(page.Document, data.Pagination.NextSelector, page.BaseUri);

                page.Document.Dispose();

                if (next == null || visited.Contains(Normalize(next)))
                    break;

                _targetPolicy.EnsureUrlAllowed(next);
                url = next;

                if (pageNumber < maxPages && data.Pagination.DelayMs > 0)
                    await Task.Delay(Math.Min(data.Pagination.DelayMs, 60_000), token);
            }
        }
        catch (FormatException ex)
        {
            // An invalid selector or regular expression: the job data is wrong, so retrying cannot help
            throw new PermanentJobException(ex.Message, ex);
        }

        var missing = (data.RequiredFields ?? [])
            .Where(name => name.Equals("items", StringComparison.OrdinalIgnoreCase) ? items.Count == 0 : HtmlExtractor.IsEmpty(fields?[name]))
            .ToList();

        if (missing.Count > 0)
            throw new PermanentJobException($"Required field(s) without a value: {string.Join(", ", missing)}. Check the selectors, or render the page in the browser if JavaScript builds it.");

        var result = new JsonObject
        {
            ["url"] = start.ToString(),
            ["finalUrl"] = finalUrl,
            ["status"] = status,
            ["renderedWith"] = useBrowser ? "browser" : "http",
            ["fields"] = fields ?? [],
        };

        if (data.Items != null)
        {
            result["items"] = items;
            result["itemCount"] = items.Count;
        }

        if (data.Pagination != null)
            result["pages"] = pages;

        if (metadata != null)
            result["metadata"] = metadata;

        if (text != null)
            result["text"] = text;

        if (html != null)
            result["html"] = html;

        context.LogInformation($"Scrape finished: {fields?.Count ?? 0} field(s), {items.Count} item(s) from {pages.Count} page(s)");

        return result.ToJsonString(_jsonOptions);
    }

    private sealed record LoadedPage(IDocument Document, string FinalUrl, int? Status, string RenderedWith)
    {
        public Uri BaseUri => Uri.TryCreate(Document.BaseUri, UriKind.Absolute, out var uri) ? uri : new Uri(FinalUrl);
    }

    private static bool LooksIncomplete(LoadedPage page, WebScrapeJobData data)
    {
        if (data.Items != null && !string.IsNullOrWhiteSpace(data.Items.Selector) && HtmlExtractor.ReadItems(page.Document, data.Items, page.BaseUri).Count == 0)
            return true;

        var required = data.RequiredFields?.Where(name => data.Fields?.ContainsKey(name) == true).ToList() ?? [];

        // With nothing marked required, an empty first field is the hint; with some, only those count
        var check = required.Count > 0 ? required : data.Fields?.Keys.Take(1).ToList() ?? [];

        return check.Any(name => HtmlExtractor.IsEmpty(HtmlExtractor.Read(page.Document, data.Fields[name], page.BaseUri)));
    }

    private async Task<LoadedPage> LoadAsync(string url, WebScrapeJobData data, bool useBrowser, IJobContext context, CancellationToken token)
    {
        var attempts = Math.Clamp(data.MaxAttempts, 1, _maxAttempts);

        for (var attempt = 1; ; attempt++)
        {
            TimeSpan? wait = null;
            string reason;

            try
            {
                return useBrowser ? await RenderAsync(url, data, token) : await FetchAsync(url, data, token);
            }
            catch (RetryablePageException ex)
            {
                reason = ex.Message;
                wait = ex.RetryAfter;
            }
            catch (BrowserRenderException ex) when (ex.Retryable)
            {
                reason = ex.Message;
            }
            catch (BrowserRenderException ex)
            {
                throw new PermanentJobException(ex.Message, ex);
            }
            catch (HttpRequestException ex) when (ex.InnerException is HttpTargetBlockedException blocked)
            {
                throw new PermanentJobException(blocked.Message, ex);
            }
            catch (HttpRequestException ex)
            {
                reason = ex.Message;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                reason = $"no answer within {data.TimeoutSeconds} seconds";
            }

            if (attempt >= attempts)
                throw new HttpRequestException($"Could not load {HttpRequestSenderJob.Describe(null, url)} after {attempts} attempt(s): {reason}");

            var delay = wait is { } retryAfter ? TimeSpan.FromSeconds(Math.Min(60, Math.Max(0, retryAfter.TotalSeconds))) : Backoff(attempt);

            context.LogWarning($"Attempt {attempt} failed ({reason}); retrying in {delay.TotalSeconds:0.#}s");
            await Task.Delay(delay, token);
        }
    }

    private async Task<LoadedPage> FetchAsync(string url, WebScrapeJobData data, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(data.TimeoutSeconds, 1, 300)));

        var client = _httpClientFactory.CreateClient(HttpRequestSenderJob.DefaultClientName);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);

        request.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(data.UserAgent) ? DefaultUserAgent : data.UserAgent);
        request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");

        if (!string.IsNullOrWhiteSpace(data.AcceptLanguage))
            request.Headers.TryAddWithoutValidation("Accept-Language", data.AcceptLanguage);

        foreach (var (name, value) in data.Headers ?? [])
        {
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, value);
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        var status = (int)response.StatusCode;

        if (status is 408 or 425 or 429 or >= 500)
            throw new RetryablePageException($"{status} {response.ReasonPhrase}", RetryAfterOf(response));

        if (!response.IsSuccessStatusCode)
            throw new PermanentJobException($"The page answered {status} {response.ReasonPhrase}.");

        var finalUrl = response.RequestMessage?.RequestUri?.ToString() ?? url;
        var body = await ReadLimitedAsync(response, _options.MaxResponseBodyBytes, timeout.Token);
        var document = await HtmlExtractor.ParseAsync(body, finalUrl, response.Content.Headers.ContentType?.ToString(), timeout.Token);

        return new LoadedPage(document, finalUrl, status, "http");
    }

    /// <summary>
    /// The job's own browser, or null to use the worker's. Refused unless HttpWorker:Browser:AllowedEndpoints covers it,
    /// since the worker connects to it from inside its network.
    /// </summary>
    private string ResolveBrowserEndpoint(WebScrapeJobData data)
    {
        if (string.IsNullOrWhiteSpace(data.BrowserEndpoint))
            return null;

        var endpoint = BrowserEndpoints.Parse(data.BrowserEndpoint)
                       ?? throw new PermanentJobException($"browserEndpoint '{data.BrowserEndpoint}' is not an http(s) or ws(s) address such as http://10.0.0.12:9222.");

        if (!BrowserEndpoints.IsAllowed(endpoint, _options.Browser?.AllowedEndpoints))
            throw new PermanentJobException($"browserEndpoint {endpoint.Host}:{endpoint.Port} is not allowed on this worker. Add it, its host or its IP range to HttpWorker:Browser:AllowedEndpoints.");

        return endpoint.ToString();
    }

    private async Task<LoadedPage> RenderAsync(string url, WebScrapeJobData data, CancellationToken token)
    {
        var headers = new Dictionary<string, string>(data.Headers ?? [], StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(data.AcceptLanguage))
            headers.TryAdd("Accept-Language", data.AcceptLanguage);

        // Headless Chrome names itself "HeadlessChrome" in its user agent, which many sites refuse
        var userAgent = string.IsNullOrWhiteSpace(data.UserAgent) ? DefaultUserAgent : data.UserAgent;
        var page = await _renderer.RenderAsync(new RenderRequest(url, headers, userAgent, TimeSpan.FromSeconds(Math.Clamp(data.TimeoutSeconds, 1, 300)), data.Browser, ResolveBrowserEndpoint(data)), token);

        if (page.Status is 408 or 425 or 429 or >= 500)
            throw new RetryablePageException($"{page.Status} from the page", null);

        if (page.Status is >= 400)
            throw new PermanentJobException($"The page answered {page.Status}.");

        var document = await HtmlExtractor.ParseAsync(page.Html, page.FinalUrl ?? url, token);

        return new LoadedPage(document, page.FinalUrl ?? url, page.Status, "browser");
    }

    private static async Task<MemoryStream> ReadLimitedAsync(HttpResponseMessage response, long maxBytes, CancellationToken token)
    {
        if (maxBytes > 0 && response.Content.Headers.ContentLength > maxBytes)
            throw new PermanentJobException($"The page is larger than HttpWorker:MaxResponseBodyBytes ({maxBytes:N0} bytes).");

        var buffer = new MemoryStream();

        await using var stream = await response.Content.ReadAsStreamAsync(token);

        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, token)) > 0)
        {
            buffer.Write(chunk, 0, read);

            if (maxBytes > 0 && buffer.Length > maxBytes)
                throw new PermanentJobException($"The page is larger than HttpWorker:MaxResponseBodyBytes ({maxBytes:N0} bytes).");
        }

        buffer.Position = 0;

        return buffer;
    }

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var retryAfter = response.Headers.RetryAfter;

        if (retryAfter?.Delta is { } delta)
            return delta;

        if (retryAfter?.Date is { } date)
            return date - DateTimeOffset.UtcNow;

        return null;
    }

    private static string Truncate(string value, int max) => max > 0 && value.Length > max ? value[..max] + "...(truncated)" : value;

    private static string Normalize(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Query).TrimEnd('/') : url;

    private sealed class RetryablePageException(string message, TimeSpan? retryAfter) : Exception(message)
    {
        public TimeSpan? RetryAfter { get; } = retryAfter;
    }
}
