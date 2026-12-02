using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Ai;

namespace Milvaion.UnitTests.WorkerTests;

/// <summary>
/// The real provider code and SDKs against a stub server on this machine. Nothing here reaches a provider.
/// </summary>
[Trait("Worker Unit Tests", "AI client: provider routing, streaming and errors against a local stub.")]
public class AiClientTests
{
    private sealed class StubServer(WebApplication app, string url) : IAsyncDisposable
    {
        public string Url { get; } = url;

        public static async Task<StubServer> StartAsync(int status, string contentType, string body)
        {
            var builder = WebApplication.CreateSlimBuilder();

            builder.Logging.ClearProviders();

            var app = builder.Build();

            app.Urls.Add("http://127.0.0.1:0");
            app.Run(async context =>
            {
                context.Response.StatusCode = status;
                context.Response.ContentType = contentType;

                await context.Response.WriteAsync(body);
            });

            await app.StartAsync();

            return new StubServer(app, app.Urls.First());
        }

        public ValueTask DisposeAsync() => app.DisposeAsync();
    }

    private static IAiClient Client() => new ServiceCollection().AddMilvaionAi().BuildServiceProvider().GetRequiredService<IAiClient>();

    private static AiProviderConfig Connection(AiProviderType type, string url) => new() { Type = type, BaseUrl = url, ApiKey = "test-key", DefaultModel = "test-model", TimeoutSeconds = 20 };

    private static async Task<(string Streamed, AiCompletion Completion)> StreamAsync(AiProviderConfig connection)
    {
        var text = string.Empty;
        AiCompletion completion = null;

        await foreach (var item in Client().StreamAsync(connection, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 }))
        {
            completion.Should().BeNull("the completion is the last event");
            text += item.Text;
            completion = item.Completion;
        }

        return (text, completion);
    }

    private const string _anthropicStream = """
        event: message_start
        data: {"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":7,"output_tokens":1}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":"","citations":null}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hel"}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"lo"}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":0}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"end_turn","stop_sequence":null},"usage":{"output_tokens":4}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    private const string _openAiStream = """
        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{"role":"assistant","content":"Hel"},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{"content":"lo"},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[],"usage":{"prompt_tokens":7,"completion_tokens":4,"total_tokens":11}}

        data: [DONE]


        """;

    private const string _geminiStream = """
        data: {"candidates":[{"content":{"parts":[{"text":"Hel"}]}}],"usageMetadata":{"promptTokenCount":7,"candidatesTokenCount":1},"modelVersion":"gemini-test"}

        data: {"candidates":[{"content":{"parts":[{"text":"lo"}]},"finishReason":"STOP"}],"usageMetadata":{"promptTokenCount":7,"candidatesTokenCount":4},"modelVersion":"gemini-test"}


        """;

    [Theory]
    [InlineData(AiProviderType.Anthropic, _anthropicStream)]
    [InlineData(AiProviderType.OpenAI, _openAiStream)]
    [InlineData(AiProviderType.OpenAICompatible, _openAiStream)]
    [InlineData(AiProviderType.Gemini, _geminiStream)]
    public async Task Stream_ShouldReturnTextThenTheCompletion(AiProviderType type, string body)
    {
        await using var server = await StubServer.StartAsync(200, "text/event-stream", body.ReplaceLineEndings("\n"));

        var (streamed, completion) = await StreamAsync(Connection(type, server.Url));

        streamed.Should().Be("Hello");
        completion.Text.Should().Be("Hello");
        completion.StopReason.Should().Be("end");
        completion.InputTokens.Should().Be(7);
        completion.OutputTokens.Should().Be(4);
        completion.Model.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData(AiProviderType.Anthropic)]
    [InlineData(AiProviderType.OpenAI)]
    [InlineData(AiProviderType.Gemini)]
    public async Task RejectedRequest_ShouldBePermanent_WhenCompletingAndStreaming(AiProviderType type)
    {
        await using var server = await StubServer.StartAsync(401, "application/json", """{"type":"error","error":{"type":"authentication_error","message":"bad key"}}""");

        var connection = Connection(type, server.Url);

        var complete = () => Client().CompleteAsync(connection, new AiCompletionRequest { Prompt = "hi", MaxTokens = 10 });
        var stream = () => StreamAsync(connection);

        (await complete.Should().ThrowAsync<AiProviderException>()).Which.IsTransient.Should().BeFalse();
        (await stream.Should().ThrowAsync<AiProviderException>()).Which.IsTransient.Should().BeFalse();
    }

    [Fact]
    public async Task UnknownProvider_ShouldBePermanent()
    {
        var act = () => new AiClient([]).CompleteAsync(new AiProviderConfig { Type = AiProviderType.Gemini }, new AiCompletionRequest());

        (await act.Should().ThrowAsync<AiProviderException>()).Which.IsTransient.Should().BeFalse();
    }

    [Theory]
    [InlineData(AiProviderType.OpenAI, "http://ollama:11434/v1", true)]
    [InlineData(AiProviderType.OpenAICompatible, "http://ollama:11434/v1", true)]
    [InlineData(AiProviderType.OpenAI, null, false)]
    [InlineData(AiProviderType.Anthropic, "http://proxy", false)]
    [InlineData(AiProviderType.Gemini, "http://proxy", false)]
    public void OnlyOpenAiStyleServersWithABaseUrl_MayHaveNoKey(AiProviderType type, string baseUrl, bool expected)
        => new AiProviderConfig { Type = type, BaseUrl = baseUrl }.AllowsMissingKey.Should().Be(expected);
}
