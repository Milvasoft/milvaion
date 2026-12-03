using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Ai;
using Milvaion.Infrastructure;

namespace Milvaion.UnitTests.InfrastructureTests.Ai;

/// <summary>
/// Where the API's AI calls may go. Base URLs are typed in by project members.
/// </summary>
[Trait("Infrastructure Unit Tests", "Outbound AI calls unit tests.")]
public class AiOutboundTests
{
    private const string _answer = """{"id":"1","object":"chat.completion","created":1,"model":"m","choices":[{"index":0,"message":{"role":"assistant","content":"hi"},"finish_reason":"stop"}],"usage":{"prompt_tokens":1,"completion_tokens":1,"total_tokens":2}}""";

    private sealed class Server : IAsyncDisposable
    {
        public WebApplication App { get; init; }
        public List<string> Keys { get; } = [];
        public string Url => App.Urls.First();

        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static async Task<Server> StartAsync(Func<HttpContext, Task> answer)
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        var server = new Server { App = app };

        app.Run(context =>
        {
            server.Keys.Add(context.Request.Headers.Authorization.ToString());
            return answer(context);
        });

        await app.StartAsync();

        return server;
    }

    private static Task Answer(HttpContext context, string body)
    {
        context.Response.ContentType = "application/json";
        return context.Response.WriteAsync(body);
    }

    private static IAiClient Client(bool allowPrivate, long maxAnswerBytes = 64 * 1024 * 1024, DelegatingHandler network = null)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["MilvaionConfig:Ai:AllowPrivateAddresses"] = allowPrivate.ToString(),
            ["MilvaionConfig:Ai:MaxAnswerBytes"] = maxAnswerBytes.ToString()
        }).Build();

        var services = new ServiceCollection().AddLogging().AddAiProviders(configuration);

        // Added last, so it sits next to the network.
        if (network != null)
            services.AddHttpClient(AiServiceCollectionExtensions.HttpClientName).AddHttpMessageHandler(() => network);

        return services.BuildServiceProvider().GetRequiredService<IAiClient>();
    }

    private static Task<AiCompletion> CallAsync(IAiClient client, string baseUrl, AiProviderType type = AiProviderType.OpenAICompatible)
        => client.CompleteAsync(new AiProviderConfig { Type = type, BaseUrl = baseUrl, ApiKey = "sk-key", DefaultModel = "m", TimeoutSeconds = 20 }, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 });

    [Fact]
    public async Task PrivateAddress_ShouldBeAllowedOnlyWhenTheServerAllowsIt()
    {
        await using var server = await StartAsync(c => Answer(c, _answer));

        (await CallAsync(Client(allowPrivate: true), $"{server.Url}/v1")).Text.Should().Be("hi");

        foreach (var type in new[] { AiProviderType.OpenAICompatible, AiProviderType.Anthropic, AiProviderType.Gemini })
        {
            server.Keys.Clear();

            var act = () => CallAsync(Client(allowPrivate: false), $"{server.Url}/v1", type);

            await act.Should().ThrowAsync<AiProviderException>(type.ToString());
            server.Keys.Should().BeEmpty(type.ToString());
        }
    }

    [Fact]
    public async Task PrivateAddress_ShouldBeAllowedForAConnectionThatMayUseOne()
    {
        await using var server = await StartAsync(c => Answer(c, _answer));
        var client = Client(allowPrivate: false);

        var allowed = new AiProviderConfig { Type = AiProviderType.OpenAICompatible, BaseUrl = $"{server.Url}/v1", ApiKey = "k", DefaultModel = "m", TimeoutSeconds = 20, AllowPrivateNetwork = true };

        (await client.CompleteAsync(allowed, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 })).Text.Should().Be("hi");

        var other = () => CallAsync(client, $"{server.Url}/v1");
        await other.Should().ThrowAsync<AiProviderException>("another connection still may not");

        var linkLocal = () => client.CompleteAsync(new AiProviderConfig { Type = AiProviderType.OpenAICompatible, BaseUrl = "http://169.254.169.254/v1", ApiKey = "k", DefaultModel = "m", TimeoutSeconds = 20, AllowPrivateNetwork = true }, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 });
        (await linkLocal.Should().ThrowAsync<AiProviderException>()).Which.ToString().Should().Contain("may not be contacted");

        System.Text.Json.JsonSerializer.Serialize(allowed).Should().NotContain("AllowPrivateNetwork", "it is never sent to a worker");
    }

    [Theory]
    [InlineData("http://169.254.169.254/v1")]
    [InlineData("http://[fe80::1]/v1")]
    [InlineData("http://[::ffff:169.254.169.254]/v1")]
    public async Task MetadataAddress_ShouldNeverBeContacted(string url)
    {
        var act = () => CallAsync(Client(allowPrivate: true), url);

        (await act.Should().ThrowAsync<AiProviderException>()).Which.ToString().Should().Contain("may not be contacted");
    }

    [Fact]
    public async Task Redirect_ShouldNotTakeTheKeyElsewhere()
    {
        await using var other = await StartAsync(c => Answer(c, _answer));
        await using var server = await StartAsync(c => { c.Response.Redirect($"{other.Url}/v1/chat/completions", false, true); return Task.CompletedTask; });

        var act = () => CallAsync(Client(allowPrivate: true), $"{server.Url}/v1");

        await act.Should().ThrowAsync<AiProviderException>();
        other.Keys.Should().BeEmpty();
    }

    [Fact]
    public async Task AnswerWithoutEnd_ShouldBeStoppedWhileItIsReceived()
    {
        await using var server = await StartAsync(async c =>
        {
            c.Response.ContentType = "text/event-stream";
            var chunk = System.Text.Encoding.UTF8.GetBytes(": " + new string('x', 64 * 1024) + "\n");
            var until = DateTime.UtcNow.AddSeconds(20);

            // Without end, until the reader goes away. What it writes after that is thrown away, so it proves nothing.
            while (!c.RequestAborted.IsCancellationRequested && DateTime.UtcNow < until)
                await c.Response.Body.WriteAsync(chunk, c.RequestAborted);
        });

        var counter = new ReadCounter();
        var act = async () =>
        {
            await foreach (var _ in Client(allowPrivate: true, maxAnswerBytes: 1024 * 1024, counter).StreamAsync(new AiProviderConfig { Type = AiProviderType.OpenAICompatible, BaseUrl = $"{server.Url}/v1", ApiKey = "k", DefaultModel = "m", TimeoutSeconds = 30 }, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 }))
            {
            }
        };

        (await act.Should().ThrowAsync<Exception>()).Which.ToString().Should().Contain("larger than 1048576 bytes");

        // What the client took from the network: the limit and at most one more read buffer.
        counter.Read.Should().BeGreaterThan(1024 * 1024).And.BeLessThan(1024 * 1024 + 256 * 1024);
    }

    /// <summary>
    /// Counts the bytes of answers as they come from the network, under every other handler.
    /// </summary>
    private sealed class ReadCounter : DelegatingHandler
    {
        private long _read;

        public long Read => Interlocked.Read(ref _read);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            var inner = response.Content;
            var content = new StreamContent(new CountingStream(await inner.ReadAsStreamAsync(cancellationToken), this));

            foreach (var header in inner.Headers)
                content.Headers.TryAddWithoutValidation(header.Key, header.Value);

            response.Content = content;

            return response;
        }

        private sealed class CountingStream(Stream inner, ReadCounter counter) : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => Counted(inner.Read(buffer, offset, count));
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Counted(await inner.ReadAsync(buffer, cancellationToken));
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                    inner.Dispose();

                base.Dispose(disposing);
            }

            private int Counted(int read)
            {
                Interlocked.Add(ref counter._read, read);
                return read;
            }
        }
    }
}
