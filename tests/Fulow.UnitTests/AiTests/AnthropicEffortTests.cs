using FluentAssertions;
using Fulow.Ai;
using System.Net;
using System.Text;

namespace Fulow.UnitTests.AiTests;

/// <summary>
/// Smaller and older Claude models have no effort setting and refuse a request that has one.
/// </summary>
[Trait("Application Unit Tests", "Anthropic models without an effort setting.")]
public class AnthropicEffortTests
{
    [Fact]
    public async Task CompleteAsync_ShouldAnswerWithoutEffort_WhenTheModelRefusesIt()
    {
        var server = new Server();
        var provider = new AnthropicAiProvider(server);
        var request = new AiCompletionRequest
        {
            Config = new AiProviderConfig { Type = AiProviderType.Anthropic, TimeoutSeconds = 30 },
            ApiKey = "k",
            Model = "claude-haiku-4-5",
            MaxTokens = 100,
            Prompt = "hi",
            Effort = "low"
        };

        (await provider.CompleteAsync(request, CancellationToken.None)).Text.Should().Be("ok");
        (await provider.CompleteAsync(request, CancellationToken.None)).Text.Should().Be("ok");

        // Refused once, then remembered.
        server.Bodies.Select(b => b.Contains("output_config")).Should().Equal(true, false, false);
    }

    private sealed class Server : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Bodies { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken);

            Bodies.Add(body);

            return body.Contains("output_config")
                ? Json(HttpStatusCode.BadRequest, """{"type":"error","error":{"type":"invalid_request_error","message":"This model does not support the effort parameter."}}""")
                : Json(HttpStatusCode.OK, """{"id":"msg_1","type":"message","role":"assistant","model":"claude-haiku-4-5","content":[{"type":"text","text":"ok"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}
