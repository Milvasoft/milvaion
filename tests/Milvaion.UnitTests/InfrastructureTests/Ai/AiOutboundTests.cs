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

    private static IAiClient Client(bool allowPrivate, long maxAnswerBytes = 64 * 1024 * 1024)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["MilvaionConfig:Ai:AllowPrivateAddresses"] = allowPrivate.ToString(),
            ["MilvaionConfig:Ai:MaxAnswerBytes"] = maxAnswerBytes.ToString()
        }).Build();

        return new ServiceCollection().AddLogging().AddAiProviders(configuration).BuildServiceProvider().GetRequiredService<IAiClient>();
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
        var written = 0L;

        await using var server = await StartAsync(async c =>
        {
            c.Response.ContentType = "text/event-stream";
            var chunk = System.Text.Encoding.UTF8.GetBytes(": " + new string('x', 64 * 1024) + "\n");

            // Ten seconds of data unless the reader stops.
            for (var i = 0; i < 10_000 && !c.RequestAborted.IsCancellationRequested; i++)
            {
                await c.Response.Body.WriteAsync(chunk, c.RequestAborted);
                written += chunk.Length;
            }
        });

        var act = async () =>
        {
            await foreach (var _ in Client(allowPrivate: true, maxAnswerBytes: 1024 * 1024).StreamAsync(new AiProviderConfig { Type = AiProviderType.OpenAICompatible, BaseUrl = $"{server.Url}/v1", ApiKey = "k", DefaultModel = "m", TimeoutSeconds = 30 }, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 }))
            {
            }
        };

        await act.Should().ThrowAsync<Exception>();
        written.Should().BeLessThan(64L * 1024 * 1024, "reading stopped long before the end");
    }
}
