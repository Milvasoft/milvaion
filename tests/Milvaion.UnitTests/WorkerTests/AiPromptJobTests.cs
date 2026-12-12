using AiWorker.Jobs;
using AiWorker.Options;
using FluentAssertions;
using Milvaion.Ai;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Moq;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.WorkerTests;

[Trait("Worker Unit Tests", "AiWorker job: provider selection, retries and results.")]
public class AiPromptJobTests
{
    private sealed class FakeProvider(AiProviderType type, Func<AiCompletionRequest, AiCompletion> answer) : IAiProvider
    {
        public AiProviderType Type { get; } = type;
        public AiCompletionRequest LastRequest { get; private set; }

        public Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
        {
            LastRequest = request;

            return Task.FromResult(answer(request));
        }

        public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static AiWorkerOptions Options() => new()
    {
        DefaultConfigName = "Claude",
        Providers = new()
        {
            ["Claude"] = new AiProviderConfig { Type = AiProviderType.Anthropic, ApiKey = "config-key", DefaultModel = "claude-opus-5-5" },
            ["OpenAI"] = new AiProviderConfig { Type = AiProviderType.OpenAI, ApiKey = "openai-key", DefaultModel = "gpt-5" }
        }
    };

    private static Task<AiJobResult> Run(AiJobData data, params IAiProvider[] providers) => Run(data, null, providers);

    private static Task<AiJobResult> Run(AiJobData data, AiProviderConfig resolvedConnection, params IAiProvider[] providers)
    {
        var context = new Mock<IJobContext>();

        context.Setup(c => c.GetData<AiJobConnection>()).Returns(new AiJobConnection { Connection = data.Connection, ResolvedConnection = resolvedConnection });
        context.Setup(c => c.GetRequiredData<AiJobData>()).Returns(data);
        context.SetupGet(c => c.CancellationToken).Returns(CancellationToken.None);

        var job = new AiPromptJob(new AiClient(providers), Microsoft.Extensions.Options.Options.Create(Options()));

        return job.ExecuteAsync(context.Object);
    }

    [Fact]
    public async Task Execute_ShouldRenderPromptAndUseConfigDefaults()
    {
        var provider = new FakeProvider(AiProviderType.Anthropic, r => new AiCompletion { Text = "ok", StopReason = "end", InputTokens = 5, OutputTokens = 1 });

        var result = await Run(new AiJobData { Prompt = "Summarize {{text}}", SystemPrompt = "Be brief about {{topic}}", Variables = new() { ["text"] = "logs", ["topic"] = "errors" } }, provider);

        provider.LastRequest.Prompt.Should().Be("Summarize logs");
        provider.LastRequest.SystemPrompt.Should().Be("Be brief about errors");
        provider.LastRequest.Model.Should().Be("claude-opus-5-5");
        provider.LastRequest.ApiKey.Should().Be("config-key");
        provider.LastRequest.JsonOutput.Should().BeFalse();

        result.Text.Should().Be("ok");
        result.Json.Should().BeNull();
        result.Provider.Should().Be("Anthropic");
        result.ConfigName.Should().Be("Claude");
        result.Model.Should().Be("claude-opus-5-5");
        result.InputTokens.Should().Be(5);
    }

    [Fact]
    public async Task Execute_ShouldUseNamedConfigModelAndKeyOverrides()
    {
        var claude = new FakeProvider(AiProviderType.Anthropic, _ => throw new InvalidOperationException("wrong provider"));
        var openAi = new FakeProvider(AiProviderType.OpenAI, r => new AiCompletion { Text = "hi", Model = "gpt-5-mini-2026" });

        var result = await Run(new AiJobData { ConfigName = "openai", Model = "gpt-5-mini", ApiKey = "job-key", Prompt = "x" }, claude, openAi);

        openAi.LastRequest.Model.Should().Be("gpt-5-mini");
        openAi.LastRequest.ApiKey.Should().Be("job-key");
        result.ConfigName.Should().Be("OpenAI");
        result.Model.Should().Be("gpt-5-mini-2026");
    }

    [Fact]
    public async Task Execute_WithJsonFormat_ShouldReturnParsedObject()
    {
        var provider = new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion { Text = "```json\n{\"subject\":\"Hi\"}\n```", StopReason = "end" });

        var result = await Run(new AiJobData { Prompt = "x", ResponseFormat = AiResponseFormat.Json }, provider);

        provider.LastRequest.JsonOutput.Should().BeTrue();
        ((JsonNode)result.Json)!["subject"]!.GetValue<string>().Should().Be("Hi");
    }

    [Fact]
    public async Task Execute_WithJsonFormatAndInvalidAnswer_ShouldRetry()
    {
        var provider = new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion { Text = "not json", StopReason = "end" });

        var act = () => Run(new AiJobData { Prompt = "x", ResponseFormat = AiResponseFormat.Json }, provider);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task Execute_WithJsonCutOffAtMaxTokens_ShouldFailWithoutRetry()
    {
        var provider = new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion { Text = "{\"a\":", StopReason = "max_tokens" });

        var act = () => Run(new AiJobData { Prompt = "x", ResponseFormat = AiResponseFormat.Json }, provider);

        await act.Should().ThrowAsync<PermanentJobException>().WithMessage("*cut off*");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_ShouldRetryOnlyTransientProviderErrors(bool transient)
    {
        var provider = new FakeProvider(AiProviderType.Anthropic, _ => throw new AiProviderException("boom", transient));

        var act = () => Run(new AiJobData { Prompt = "x" }, provider);

        if (transient)
            await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        else
            await act.Should().ThrowAsync<PermanentJobException>().WithMessage("boom");
    }

    [Fact]
    public async Task Execute_WithUnknownConfig_ShouldFailWithoutRetry()
    {
        var act = () => Run(new AiJobData { ConfigName = "Missing", Prompt = "x" }, new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion()));

        await act.Should().ThrowAsync<PermanentJobException>().WithMessage("*'Missing' not found*Claude, OpenAI*");
    }

    [Fact]
    public async Task Execute_WithoutPrompt_ShouldFailWithoutRetry()
    {
        var act = () => Run(new AiJobData { Prompt = " " }, new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion()));

        await act.Should().ThrowAsync<PermanentJobException>();
    }

    [Fact]
    public async Task Execute_WithModelOnly_ShouldRunOnTheConfigurationThatListsIt()
    {
        var claude = new FakeProvider(AiProviderType.Anthropic, _ => throw new InvalidOperationException("wrong provider"));
        var openAi = new FakeProvider(AiProviderType.OpenAI, _ => new AiCompletion { Text = "hi" });

        var result = await Run(new AiJobData { Model = "gpt-5", Prompt = "x" }, claude, openAi);

        result.ConfigName.Should().Be("OpenAI");
        openAi.LastRequest.ApiKey.Should().Be("openai-key");
    }

    [Fact]
    public async Task Execute_WithModelListedUnderAnotherConfiguration_ShouldFailWithoutRetry()
    {
        var act = () => Run(new AiJobData { ConfigName = "Claude", Model = "gpt-5", Prompt = "x" }, new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion()));

        await act.Should().ThrowAsync<PermanentJobException>().WithMessage("*configured under 'OpenAI', not 'Claude'*");
    }

    [Fact]
    public async Task Execute_WithResolvedConnection_ShouldUseItInsteadOfTheWorkerConfiguration()
    {
        var claude = new FakeProvider(AiProviderType.Anthropic, _ => throw new InvalidOperationException("wrong provider"));
        var gemini = new FakeProvider(AiProviderType.Gemini, _ => new AiCompletion { Text = "hi" });
        var connection = new AiProviderConfig { Type = AiProviderType.Gemini, ApiKey = "connection-key", DefaultModel = "gemini-test" };

        // The worker lists gpt-5 under OpenAI; a connection is not bound by the worker's lists.
        var result = await Run(new AiJobData { Connection = "Claude", ConfigName = "OpenAI", Model = "gpt-5", Prompt = "x" }, connection, claude, gemini);

        gemini.LastRequest.ApiKey.Should().Be("connection-key");
        gemini.LastRequest.Model.Should().Be("gpt-5");
        result.ConfigName.Should().Be("Claude");
        result.Connection.Should().Be("Claude");
        result.Provider.Should().Be("Gemini");
    }

    [Fact]
    public async Task Execute_WithConnectionTheProjectDoesNotHave_ShouldFallBackToTheWorkerConfiguration()
    {
        var openAi = new FakeProvider(AiProviderType.OpenAI, _ => new AiCompletion { Text = "hi" });

        var result = await Run(new AiJobData { Connection = "openai", Prompt = "x" }, openAi);

        result.ConfigName.Should().Be("OpenAI");
        result.Connection.Should().BeNull("the worker's own configuration was used");
        openAi.LastRequest.ApiKey.Should().Be("openai-key");
    }

    [Fact]
    public async Task Execute_WithUnknownConnection_ShouldFailWithoutRetry()
    {
        var act = () => Run(new AiJobData { Connection = "missing", Prompt = "x" }, new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion()));

        await act.Should().ThrowAsync<PermanentJobException>().WithMessage("*connection 'missing' not found*");
    }

    [Fact]
    public async Task Execute_ShouldIgnoreResolvedSettingsWithoutAConnectionName()
    {
        var claude = new FakeProvider(AiProviderType.Anthropic, _ => new AiCompletion { Text = "hi" });

        await Run(new AiJobData { Prompt = "x" }, new AiProviderConfig { Type = AiProviderType.Gemini, ApiKey = "typed-in" }, claude);

        claude.LastRequest.ApiKey.Should().Be("config-key");
    }
}
