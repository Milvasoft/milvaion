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

        /// <summary>Body of the last request.</summary>
        public string LastBody { get; private set; }

        public static async Task<StubServer> StartAsync(int status, string contentType, string body)
        {
            var builder = WebApplication.CreateSlimBuilder();

            builder.Logging.ClearProviders();

            var app = builder.Build();

            StubServer server = null;

            app.Urls.Add("http://127.0.0.1:0");
            app.Run(async context =>
            {
                server.LastBody = await new StreamReader(context.Request.Body).ReadToEndAsync();
                context.Response.StatusCode = status;
                context.Response.ContentType = contentType;

                await context.Response.WriteAsync(body);
            });

            await app.StartAsync();

            return server = new StubServer(app, app.Urls.First());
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

    private const string _anthropicToolStream = """
        event: message_start
        data: {"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":7,"output_tokens":1}}}

        event: content_block_start
        data: {"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":"","signature":""}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig-1"}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":0}

        event: content_block_start
        data: {"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_1","name":"get_job","input":{},"caller":{"type":"direct"}}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"jobId\":"}}

        event: content_block_delta
        data: {"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"\"abc\"}"}}

        event: content_block_stop
        data: {"type":"content_block_stop","index":1}

        event: message_delta
        data: {"type":"message_delta","delta":{"stop_reason":"tool_use","stop_sequence":null},"usage":{"output_tokens":4}}

        event: message_stop
        data: {"type":"message_stop"}


        """;

    private const string _openAiToolStream = """
        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"toolu_1","type":"function","function":{"name":"get_job","arguments":""}}]},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"jobId\":"}}]},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"abc\"}"}}]},"finish_reason":null}]}

        data: {"id":"c1","object":"chat.completion.chunk","created":1,"model":"gpt-test","choices":[{"index":0,"delta":{},"finish_reason":"tool_calls"}]}

        data: [DONE]


        """;

    private const string _geminiToolStream = """
        data: {"candidates":[{"content":{"parts":[{"functionCall":{"id":"toolu_1","name":"get_job","args":{"jobId":"abc"}},"thoughtSignature":"sig-1"}]},"finishReason":"STOP"}],"modelVersion":"gemini-test"}


        """;

    [Theory]
    [InlineData(AiProviderType.Anthropic, _anthropicToolStream, "sig-1")]
    [InlineData(AiProviderType.OpenAI, _openAiToolStream, null)]
    [InlineData(AiProviderType.Gemini, _geminiToolStream, "sig-1")]
    public async Task ToolCalls_ShouldBeRead_AndGoBackWithTheirResults(AiProviderType type, string body, string kept)
    {
        await using var server = await StubServer.StartAsync(200, "text/event-stream", body.ReplaceLineEndings("\n"));

        var connection = Connection(type, server.Url);
        var tool = new AiToolDefinition("get_job", "Reads a job.", """{"type":"object","properties":{"jobId":{"type":"string"}},"required":["jobId"]}""");
        var question = new AiMessage { Role = AiMessageRole.User, Text = "which job?" };

        async Task<AiCompletion> Ask(params AiMessage[] messages)
        {
            AiCompletion completion = null;

            await foreach (var item in Client().StreamAsync(connection, new AiCompletionRequest { Messages = messages, Tools = [tool], MaxTokens = 10 }))
                completion = item.Completion;

            return completion;
        }

        var first = await Ask(question);

        first.StopReason.Should().Be("tool_use");
        var call = first.ToolCalls.Should().ContainSingle().Subject;
        call.Id.Should().Be("toolu_1");
        call.Name.Should().Be("get_job");
        call.Arguments.Replace(" ", "").Should().Be("""{"jobId":"abc"}""");
        server.LastBody.Should().Contain("Reads a job.").And.Contain("which job?").And.Contain("\"required\"");

        await Ask(question,
                  new AiMessage { Role = AiMessageRole.Assistant, Text = first.Text, ToolCalls = first.ToolCalls, ProviderContent = first.ProviderContent },
                  new AiMessage { Role = AiMessageRole.Tool, ToolResults = [new AiToolResult(call.Id, call.Name, "it is Invoices", false)] });

        server.LastBody.Should().Contain("it is Invoices").And.Contain("abc");

        if (kept != null)
            server.LastBody.Should().Contain(kept, "what the provider signed goes back unchanged");
    }

    [Theory]
    [InlineData(AiProviderType.Anthropic, _anthropicToolStream)]
    [InlineData(AiProviderType.Gemini, _geminiToolStream)]
    public async Task AnotherProvidersFormat_ShouldNotBeSent(AiProviderType type, string body)
    {
        await using var server = await StubServer.StartAsync(200, "text/event-stream", body.ReplaceLineEndings("\n"));

        var foreign = new AiProviderContent(type == AiProviderType.Gemini ? AiProviderType.Anthropic : AiProviderType.Gemini, """[{"type":"text","text":"foreign"}]""");

        await foreach (var _ in Client().StreamAsync(Connection(type, server.Url), new AiCompletionRequest
        {
            MaxTokens = 10,
            Messages = [new AiMessage { Role = AiMessageRole.User, Text = "a" }, new AiMessage { Role = AiMessageRole.Assistant, Text = "own words", ProviderContent = foreign }, new AiMessage { Role = AiMessageRole.User, Text = "b" }]
        }))
        {
        }

        server.LastBody.Should().Contain("own words").And.NotContain("foreign");
    }
}
