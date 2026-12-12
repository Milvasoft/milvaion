using FluentAssertions;
using HttpWorker.Jobs;
using HttpWorker.Options;
using HttpWorker.Scraping;
using HttpWorker.Security;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Moq;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.WorkerTests;

/// <summary>
/// Reading values out of HTML with CSS selectors.
/// </summary>
[Trait("Worker Unit Tests", "Web scrape: HTML extraction.")]
public sealed class HtmlExtractorTests
{
    private const string _page = """
        <html lang="tr"><head>
          <title>  Laptops  | Shop </title>
          <meta name="description" content="All laptops">
          <meta property="og:title" content="Laptops at Shop">
          <link rel="canonical" href="/laptops">
          <script type="application/ld+json">{"@type":"Product","name":"Air 13"}</script>
          <script type="application/ld+json">{ broken </script>
        </head><body>
          <h1>Laptops <small>(3)</small></h1>
          <p class="count">Showing 1.234 results</p>
          <div class="product"><h2>Air 13</h2><span class="price">₺42.999,90</span><a href="/p/air-13">more</a><img data-src="/img/air.jpg"><span class="in-stock">yes</span></div>
          <div class="product"><h2>Pro 14</h2><span class="price">$1,234.50</span><a href="https://other.example/p/pro">more</a></div>
          <div class="product"><h2>Mini</h2><span class="price">call us</span></div>
          <a rel="next" href="?page=2">Next</a>
          <script>var hidden = "not text";</script>
          <input name="q" value="laptop">
        </body></html>
        """;

    private static readonly Uri _base = new("https://shop.example/laptops/index.html");

    private static ScrapeField F(string text) => ScrapeFieldConverter.Parse(text);

    [Fact]
    public async Task Fields_ShouldReadTextAttributesNumbersAndExistence()
    {
        using var document = await HtmlExtractor.ParseAsync(_page, _base.ToString());

        var fields = HtmlExtractor.ReadFields(document, new Dictionary<string, ScrapeField>
        {
            ["title"] = F("h1"),
            ["canonical"] = F("link[rel=canonical] @href"),
            ["count"] = new() { Selector = ".count", Type = ScrapeValueType.Number },
            ["hasNext"] = new() { Selector = "a[rel=next]", Type = ScrapeValueType.Exists },
            ["hasCart"] = new() { Selector = ".cart", Type = ScrapeValueType.Exists },
            ["names"] = new() { Selector = ".product h2", All = true },
            ["missing"] = F(".nothing"),
            ["query"] = F("input[name=q]"),
            ["small"] = new() { Selector = "h1", Regex = @"\((\d+)\)", Type = ScrapeValueType.Number },
            ["image"] = F(".product img @data-src"),
        }, _base);

        fields["title"]!.GetValue<string>().Should().Be("Laptops (3)");
        fields["canonical"]!.GetValue<string>().Should().Be("https://shop.example/laptops");
        fields["count"]!.GetValue<decimal>().Should().Be(1234m);
        fields["hasNext"]!.GetValue<bool>().Should().BeTrue();
        fields["hasCart"]!.GetValue<bool>().Should().BeFalse();
        fields["names"]!.AsArray().Select(n => n!.GetValue<string>()).Should().Equal("Air 13", "Pro 14", "Mini");
        fields["missing"].Should().BeNull();
        fields["query"]!.GetValue<string>().Should().Be("laptop");
        fields["small"]!.GetValue<decimal>().Should().Be(3m);
        fields["image"]!.GetValue<string>().Should().Be("https://shop.example/img/air.jpg");
    }

    [Fact]
    public async Task Items_ShouldReadEachElement_ResolveLinks_AndLeaveUnreadableValuesNull()
    {
        using var document = await HtmlExtractor.ParseAsync(_page, _base.ToString());

        var items = HtmlExtractor.ReadItems(document, new ScrapeItems
        {
            Selector = ".product",
            Fields = new()
            {
                ["name"] = F("h2"),
                ["price"] = new() { Selector = ".price", Type = ScrapeValueType.Number },
                ["url"] = F("a @href"),
                ["inStock"] = new() { Selector = ".in-stock", Type = ScrapeValueType.Exists },
            },
        }, _base);

        items.Should().HaveCount(3);
        items[0]["price"]!.GetValue<decimal>().Should().Be(42999.90m);
        items[0]["url"]!.GetValue<string>().Should().Be("https://shop.example/p/air-13");
        items[0]["inStock"]!.GetValue<bool>().Should().BeTrue();
        items[1]["price"]!.GetValue<decimal>().Should().Be(1234.50m);
        items[1]["url"]!.GetValue<string>().Should().Be("https://other.example/p/pro");
        items[1]["inStock"]!.GetValue<bool>().Should().BeFalse();
        items[2]["price"].Should().BeNull();
        items[2]["url"].Should().BeNull();
    }

    [Fact]
    public async Task Metadata_ShouldCollectTitleOpenGraphAndValidJsonLd()
    {
        using var document = await HtmlExtractor.ParseAsync(_page, _base.ToString());

        var metadata = HtmlExtractor.ReadMetadata(document, _base);

        metadata["title"]!.GetValue<string>().Should().Be("Laptops | Shop");
        metadata["description"]!.GetValue<string>().Should().Be("All laptops");
        metadata["canonical"]!.GetValue<string>().Should().Be("https://shop.example/laptops");
        metadata["language"]!.GetValue<string>().Should().Be("tr");
        metadata["openGraph"]!["og:title"]!.GetValue<string>().Should().Be("Laptops at Shop");
        metadata["jsonLd"]!.AsArray().Should().ContainSingle().Which!["name"]!.GetValue<string>().Should().Be("Air 13");
    }

    [Fact]
    public async Task ReadableText_ShouldLeaveOutScripts_AndNextPage_ShouldResolveTheLink()
    {
        using var document = await HtmlExtractor.ParseAsync(_page, _base.ToString());

        var text = HtmlExtractor.ReadableText(document);

        text.Should().Contain("Showing 1.234 results").And.Contain("Pro 14").And.NotContain("not text");
        HtmlExtractor.NextPage(document, "a[rel=next]", _base).Should().Be("https://shop.example/laptops/index.html?page=2");
        HtmlExtractor.NextPage(document, "a.missing", _base).Should().BeNull();
    }

    [Theory]
    [InlineData("₺1.234,56", "1234.56")]
    [InlineData("$1,234.56", "1234.56")]
    [InlineData("1 234,5 €", "1234.5")]
    [InlineData("12,5", "12.5")]
    [InlineData("0.75", "0.75")]
    [InlineData("1.234", "1234")]
    [InlineData("12,345,678", "12345678")]
    [InlineData("-3,20 TL", "-3.20")]
    [InlineData("%20 indirim", "20")]
    public void ParseNumber_ShouldReadNumbersAsPagesWriteThem(string text, string expected)
        => HtmlExtractor.ParseNumber(text).Should().Be(decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void ParseNumber_ShouldBeNull_WithoutDigits() => HtmlExtractor.ParseNumber("call us").Should().BeNull();

    [Fact]
    public async Task InvalidSelectorOrRegex_ShouldBeAFormatException()
    {
        using var document = await HtmlExtractor.ParseAsync(_page, _base.ToString());

        var badSelector = () => HtmlExtractor.Read(document, F("div[[["), _base);
        var badRegex = () => HtmlExtractor.Read(document, new ScrapeField { Selector = "h1", Regex = "(" }, _base);

        badSelector.Should().Throw<FormatException>();
        badRegex.Should().Throw<FormatException>();
    }

    [Fact]
    public void Fields_ShouldBeReadFromTheShortAndTheLongForm()
    {
        var data = JsonSerializer.Deserialize<WebScrapeJobData>("""
            { "url": "https://x", "render": "Browser",
              "fields": { "a": "a.next @href", "b": { "selector": "img @src", "type": "Url" }, "c": { "selector": ".p", "type": "number", "all": true } } }
            """, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        data.Render.Should().Be(ScrapeRenderMode.Browser);
        data.Fields["a"].Should().BeEquivalentTo(new ScrapeField { Selector = "a.next", Attribute = "href" });
        data.Fields["b"].Should().BeEquivalentTo(new ScrapeField { Selector = "img", Attribute = "src", Type = ScrapeValueType.Url });
        data.Fields["c"].Should().BeEquivalentTo(new ScrapeField { Selector = ".p", Type = ScrapeValueType.Number, All = true });
    }
}

/// <summary>
/// WebScrapeJob against a local server.
/// </summary>
[Trait("Worker Unit Tests", "Web scrape: the job.")]
public sealed class WebScrapeJobTests : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly ConcurrentDictionary<string, Queue<(int Status, string ContentType, byte[] Body, string RetryAfter)>> _routes = new();
    private readonly ConcurrentQueue<string> _hits = new();
    private readonly List<string> _logs = [];

    public WebScrapeJobTests()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }

        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    public string Url { get; }

    public void Dispose() => _listener.Close();

    private void Route(string path, string html, int status = 200, string contentType = "text/html; charset=utf-8", string retryAfter = null)
        => Route(path, Encoding.UTF8.GetBytes(html), status, contentType, retryAfter);

    private void Route(string path, byte[] body, int status = 200, string contentType = "text/html; charset=utf-8", string retryAfter = null)
        => _routes.GetOrAdd(path, _ => new()).Enqueue((status, contentType, body, retryAfter));

    private static string Products(int page, bool next) => $"""
        <html><body><h1>Page {page}</h1>
        <div class="product"><h2>Item {page}a</h2><span class="price">{page}0,50 TL</span></div>
        <div class="product"><h2>Item {page}b</h2><span class="price">{page}1,00 TL</span></div>
        {(next ? $"<a rel=\"next\" href=\"/list?page={page + 1}\">next</a>" : "")}
        </body></html>
        """;

    [Fact]
    public async Task Pagination_ShouldCollectItemsOfEveryPage_AndStopAtTheLastOne()
    {
        Route("/list", Products(1, true));
        Route("/list?page=2", Products(2, true));
        Route("/list?page=3", Products(3, false));

        var result = await RunAsync(new
        {
            Url = $"{Url}/list",
            Render = "Http",
            Fields = new { title = "h1" },
            Items = new { Selector = ".product", Fields = new { name = "h2", price = new { selector = ".price", type = "Number" } } },
            Pagination = new { NextSelector = "a[rel=next]", MaxPages = 10, DelayMs = 0 },
            RequiredFields = new[] { "items", "title" },
        });

        result["fields"]!["title"]!.GetValue<string>().Should().Be("Page 1");
        result["itemCount"]!.GetValue<int>().Should().Be(6);
        result["items"]![5]!["name"]!.GetValue<string>().Should().Be("Item 3b");
        result["items"]![0]!["price"]!.GetValue<decimal>().Should().Be(10.50m);
        result["pages"]!.AsArray().Should().HaveCount(3);
        result["renderedWith"]!.GetValue<string>().Should().Be("http");
        result["metadata"].Should().NotBeNull();
    }

    [Fact]
    public async Task Pagination_ShouldStopAtMaxPages_AndAtTheItemLimit_AndOnALoop()
    {
        Route("/loop", "<div class='product'>a</div><a class='next' href='/loop'>again</a>");

        var loop = await RunAsync(new { Url = $"{Url}/loop", Render = "Http", Items = new { Selector = ".product" }, Pagination = new { NextSelector = "a.next", MaxPages = 5, DelayMs = 0 } });

        loop["pages"]!.AsArray().Should().ContainSingle();
        loop["items"]![0]!["text"]!.GetValue<string>().Should().Be("a");

        Route("/list", Products(1, true));
        Route("/list?page=2", Products(2, true));

        var limited = await RunAsync(new { Url = $"{Url}/list", Render = "Http", Items = new { Selector = ".product", Limit = 3 }, Pagination = new { NextSelector = "a[rel=next]", MaxPages = 2, DelayMs = 0 } });

        limited["itemCount"]!.GetValue<int>().Should().Be(3);
        _hits.Count(h => h.StartsWith("/list")).Should().Be(2);
    }

    [Fact]
    public async Task ServerErrors_ShouldBeRetried_HonouringRetryAfter()
    {
        Route("/flaky", "busy", 503, retryAfter: "0");
        Route("/flaky", "<h1>ok</h1>");

        var result = await RunAsync(new { Url = $"{Url}/flaky", Render = "Http", Fields = new { h = "h1" }, MaxAttempts = 3 });

        result["fields"]!["h"]!.GetValue<string>().Should().Be("ok");
        _logs.Should().Contain(l => l.Contains("Attempt 1 failed") && l.Contains("503"));
    }

    [Fact]
    public async Task ServerErrors_ShouldFailTheAttempt_WhenTheyDoNotStop()
    {
        for (var i = 0; i < 3; i++)
            Route("/down", "down", 500);

        var run = () => RunAsync(new { Url = $"{Url}/down", Render = "Http", MaxAttempts = 2 });

        (await run.Should().ThrowAsync<HttpRequestException>()).Which.Message.Should().Contain("after 2 attempt(s)");
    }

    [Fact]
    public async Task NotFound_And_MissingRequiredFields_AndBadSelectors_ShouldFailForGood()
    {
        Route("/gone", "nope", 404);
        Route("/empty", "<h1></h1>");
        Route("/page", "<h1>x</h1>");

        var notFound = () => RunAsync(new { Url = $"{Url}/gone", Render = "Http" });
        var missing = () => RunAsync(new { Url = $"{Url}/empty", Render = "Http", Fields = new { title = "h1", price = ".price" }, RequiredFields = new[] { "title", "price" } });
        var badSelector = () => RunAsync(new { Url = $"{Url}/page", Render = "Http", Fields = new { x = "div[[[" } });

        (await notFound.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("404");
        (await missing.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("title, price");
        await badSelector.Should().ThrowAsync<PermanentJobException>();
    }

    [Fact]
    public async Task PrivateAddresses_ShouldBeRefused_WhenTheWorkerBlocksThem()
    {
        var port = new Uri(Url).Port;
        var run = () => RunAsync(new { Url = $"http://127.0.0.1:{port}/page", Render = "Http" }, blockPrivate: true);

        (await run.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("127.0.0.1");
        _hits.Should().BeEmpty();
    }

    [Fact]
    public async Task BrowserRender_ShouldBeRefused_WithoutABrowser_AndNotUrlsOtherThanHttp()
    {
        var browser = () => RunAsync(new { Url = $"{Url}/page", Render = "Browser" });
        var file = () => RunAsync(new { Url = "file:///etc/passwd" });

        (await browser.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("HttpWorker:Browser:Endpoint");
        await file.Should().ThrowAsync<PermanentJobException>();
    }

    [Fact]
    public async Task Auto_ShouldLoadThePageInTheBrowser_WhenThePlainHtmlLacksTheItems()
    {
        Route("/spa", "<div id='app'></div><script src='/app.js'></script>");

        var renderer = new Mock<IPageRenderer>();

        renderer.SetupGet(r => r.IsConfigured).Returns(true);
        renderer.Setup(r => r.RenderAsync(It.IsAny<RenderRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RenderedPage("<div id='app'><div class='product'>A</div><div class='product'>B</div></div>", $"{Url}/spa#loaded", 200));

        var result = await RunAsync(new { Url = $"{Url}/spa", Items = new { Selector = ".product" } }, renderer: renderer.Object);

        result["renderedWith"]!.GetValue<string>().Should().Be("browser");
        result["itemCount"]!.GetValue<int>().Should().Be(2);
        renderer.Verify(r => r.RenderAsync(It.Is<RenderRequest>(q => q.UserAgent == WebScrapeJob.DefaultUserAgent && q.Url == $"{Url}/spa"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Auto_ShouldStayOnHttp_WhenThePlainHtmlHasTheData()
    {
        Route("/static", Products(1, false));

        var renderer = new Mock<IPageRenderer>();
        renderer.SetupGet(r => r.IsConfigured).Returns(true);

        var result = await RunAsync(new { Url = $"{Url}/static", Items = new { Selector = ".product" } }, renderer: renderer.Object);

        result["renderedWith"]!.GetValue<string>().Should().Be("http");
        renderer.Verify(r => r.RenderAsync(It.IsAny<RenderRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Charset_ShouldBeTakenFromTheContentType_AndHeadersSent()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Route("/tr", Encoding.GetEncoding(1254).GetBytes("<h1>Şişli Çağrı Ğ</h1>"), contentType: "text/html; charset=windows-1254");

        var result = await RunAsync(new { Url = $"{Url}/tr", Render = "Http", Fields = new { h = "h1" }, IncludeText = true, IncludeHtml = true, AcceptLanguage = "tr-TR", Headers = new Dictionary<string, string> { ["X-Test"] = "1" } });

        result["fields"]!["h"]!.GetValue<string>().Should().Be("Şişli Çağrı Ğ");
        result["text"]!.GetValue<string>().Should().Contain("Şişli");
        result["html"]!.GetValue<string>().Should().StartWith("<html>");
    }

    [ChromeFact]
    public async Task Browser_ShouldRunThePagesJavaScript_AndBlockPrivateAddresses()
    {
        Route("/js", """
            <html><body><div id="list"></div>
            <script>setTimeout(() => { document.getElementById('list').innerHTML = '<div class="product">From JS</div>'; }, 300);</script>
            </body></html>
            """);

        var endpoint = Environment.GetEnvironmentVariable(ChromeFactAttribute.Variable);
        var result = await RunAsync(new { Url = $"{Url}/js", Render = "Browser", Items = new { Selector = ".product" }, Browser = new { WaitForSelector = ".product" } }, browserEndpoint: endpoint);

        result["renderedWith"]!.GetValue<string>().Should().Be("browser");
        result["status"]!.GetValue<int>().Should().Be(200);
        result["items"]![0]!["text"]!.GetValue<string>().Should().Be("From JS");

        var blocked = () => RunAsync(new { Url = $"{Url}/js", Render = "Browser" }, blockPrivate: true, browserEndpoint: endpoint);

        (await blocked.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("localhost");
    }

    [Fact]
    public async Task JobBrowser_ShouldBeUsed_WhenTheWorkerAllowsIt_EvenWithoutABrowserOfItsOwn()
    {
        Route("/own", "<div class='product'>A</div>");

        var renderer = new Mock<IPageRenderer>();
        renderer.SetupGet(r => r.IsConfigured).Returns(false);
        renderer.Setup(r => r.RenderAsync(It.IsAny<RenderRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new RenderedPage("<div class='product'>A</div>", $"{Url}/own", 200));

        var result = await RunAsync(new { Url = $"{Url}/own", Render = "Browser", BrowserEndpoint = "http://172.17.0.5:9222", Items = new { Selector = ".product" } },
                                    renderer: renderer.Object, allowedEndpoints: ["172.17.0.0/16"]);

        result["renderedWith"]!.GetValue<string>().Should().Be("browser");
        renderer.Verify(r => r.RenderAsync(It.Is<RenderRequest>(q => q.Endpoint == "http://172.17.0.5:9222/"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task JobBrowser_ShouldBeRefused_WhenTheWorkerDoesNotAllowIt()
    {
        var renderer = new Mock<IPageRenderer>();
        renderer.SetupGet(r => r.IsConfigured).Returns(true);

        var notListed = () => RunAsync(new { Url = $"{Url}/page", Render = "Browser", BrowserEndpoint = "http://10.1.2.3:9222" }, renderer: renderer.Object, allowedEndpoints: ["172.17.0.0/16"]);
        var noneAllowed = () => RunAsync(new { Url = $"{Url}/page", Render = "Browser", BrowserEndpoint = "http://chrome:9222" }, renderer: renderer.Object);
        var notHttp = () => RunAsync(new { Url = $"{Url}/page", Render = "Browser", BrowserEndpoint = "file:///tmp/x" }, renderer: renderer.Object, allowedEndpoints: ["*"]);

        (await notListed.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("AllowedEndpoints");
        (await noneAllowed.Should().ThrowAsync<PermanentJobException>()).Which.Message.Should().Contain("AllowedEndpoints");
        await notHttp.Should().ThrowAsync<PermanentJobException>();
        renderer.Verify(r => r.RenderAsync(It.IsAny<RenderRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("http://chrome:9222", "chrome", true)]
    [InlineData("http://chrome:9222", "chrome:9222", true)]
    [InlineData("http://chrome:9222", "chrome:9333", false)]
    [InlineData("http://CHROME:9222", "chrome", true)]
    [InlineData("http://172.17.0.5:9222", "172.17.0.0/16", true)]
    [InlineData("http://172.18.0.5:9222", "172.17.0.0/16", false)]
    [InlineData("http://chrome:9222", "172.17.0.0/16", false)]
    [InlineData("ws://10.0.0.12:9222/devtools/browser/x", "10.0.0.12:9222", true)]
    [InlineData("http://[::1]:9222", "[::1]:9222", true)]
    [InlineData("http://evil.example:9222", "*", true)]
    [InlineData("http://chrome:9222", "", false)]
    public void BrowserEndpoints_ShouldMatchHostsPortsAndRanges(string endpoint, string entry, bool allowed)
        => BrowserEndpoints.IsAllowed(BrowserEndpoints.Parse(endpoint), entry.Length == 0 ? [] : [entry]).Should().Be(allowed);

    private async Task<JsonNode> RunAsync(object data, bool blockPrivate = false, IPageRenderer renderer = null, string browserEndpoint = null, List<string> allowedEndpoints = null)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new HttpWorkerOptions
        {
            Security = new() { BlockPrivateNetworks = blockPrivate },
            Browser = new() { Endpoint = browserEndpoint, AllowedEndpoints = allowedEndpoints ?? [] },
        });
        var policy = new HttpTargetPolicy(options);
        var factory = new Mock<IHttpClientFactory>();
        var context = new Mock<IJobContext>();
        var json = JsonSerializer.Serialize(data);

        factory.Setup(f => f.CreateClient(It.IsAny<string>())).Returns(() => new HttpClient());
        context.Setup(c => c.GetRequiredData<WebScrapeJobData>()).Returns(JsonSerializer.Deserialize<WebScrapeJobData>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }));
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);
        context.Setup(c => c.LogInformation(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>())).Callback((string message, Dictionary<string, object> _) => _logs.Add(message));
        context.Setup(c => c.LogWarning(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>())).Callback((string message, Dictionary<string, object> _) => _logs.Add(message));

        using var chrome = renderer == null ? new CdpBrowserRenderer(options, policy) : null;

        var job = new WebScrapeJob(factory.Object, policy, renderer ?? chrome, options) { Backoff = _ => TimeSpan.Zero };

        return JsonNode.Parse(await job.ExecuteAsync(context.Object));
    }

    private async Task ServeAsync()
    {
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                var path = context.Request.RawUrl ?? "/";

                _hits.Enqueue(path);

                var answer = _routes.TryGetValue(path, out var queue) && queue.Count > 0
                    ? (queue.Count > 1 ? queue.Dequeue() : queue.Peek())
                    : (404, "text/plain", "missing"u8.ToArray(), null);

                context.Response.StatusCode = answer.Status;
                context.Response.ContentType = answer.ContentType;

                if (answer.RetryAfter != null)
                    context.Response.AddHeader("Retry-After", answer.RetryAfter);

                await context.Response.OutputStream.WriteAsync(answer.Body);
                context.Response.Close();
            }
        }
        catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
            // Stopped
        }
    }
}

/// <summary>
/// Runs only when a Chrome DevTools address is given, e.g. MILVAION_TEST_CHROME=http://127.0.0.1:9222.
/// </summary>
public sealed class ChromeFactAttribute : FactAttribute
{
    public const string Variable = "MILVAION_TEST_CHROME";

    public ChromeFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
            Skip = $"Set {Variable} to a Chrome DevTools address to run browser tests.";
    }
}
