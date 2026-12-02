using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai.Usage;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Ai;
using Milvaion.Tests.Shared;
using Moq;

namespace Milvaion.UnitTests.InfrastructureTests.Ai;

[Trait("Infrastructure Unit Tests", "AI usage: cost, worker results and the API's own calls.")]
public class AiUsageTests
{
    [Fact]
    public void Cost_ShouldUseBothPrices() => AiCost.Calculate(1_000_000, 500_000, 4m, 20m).Should().Be(14m);

    [Theory]
    [InlineData(false, true, true, true)]
    [InlineData(true, false, true, true)]
    [InlineData(true, true, false, true)]
    [InlineData(true, true, true, false)]
    public void Cost_WithAnythingUnknown_ShouldBeUnknown(bool input, bool output, bool inputPrice, bool outputPrice)
        => AiCost.Calculate(input ? 10 : null, output ? 10 : null, inputPrice ? 1m : null, outputPrice ? 1m : null).Should().BeNull();

    [Fact]
    public void Cost_WithAFreeModel_ShouldBeZero() => AiCost.Calculate(10, 10, 0m, 0m).Should().Be(0m);

    [Theory]
    [InlineData(null)]
    [InlineData("plain text")]
    [InlineData("{broken")]
    [InlineData("""{"rows":3}""")]
    [InlineData("""{"Provider":"OpenAI","InputTokens":-5}""")]
    [InlineData("""{"Provider":"OpenAI","InputTokens":"many"}""")]
    public void ParseResult_ShouldIgnoreWhatIsNotAnAiResult(string result) => AiUsageRecorder.ParseResult(result).Should().BeNull();

    [Fact]
    public void ParseResult_ShouldReadTheWorkersResult()
    {
        var result = AiUsageRecorder.ParseResult("""{"Text":"hi","Provider":"Anthropic","ConfigName":"claude","Connection":"claude","Model":"m","InputTokens":7,"OutputTokens":4,"DurationMs":12}""");

        result.Connection.Should().Be("claude");
        result.InputTokens.Should().Be(7);
        result.OutputTokens.Should().Be(4);

        var id = Guid.NewGuid();

        AiUsageRecorder.DedupeKey(id, result).Should().Be(AiUsageRecorder.DedupeKey(id, result with { }));
        AiUsageRecorder.DedupeKey(id, result with { DurationMs = 13 }).Should().NotBe(AiUsageRecorder.DedupeKey(id, result), "a rerun is another call");
    }

    private static AiConnection Connection() => new()
    {
        Id = Guid.NewGuid(), ProjectId = 3, Name = "claude", Provider = AiConnectionProvider.Anthropic, DefaultModel = "m", SecretName = "k", InputPricePerMillion = 1m, OutputPricePerMillion = 2m, IsEnabled = true
    };

    private static (AiConnectionClient Client, FakeAiClient Provider, Mock<IAiUsageRecorder> Recorder) NewClient(Mock<IAiBudgetGuard> budgets = null)
    {
        var provider = new FakeAiClient();
        var recorder = new Mock<IAiUsageRecorder>();
        var resolver = new Mock<ISecretResolver>();

        resolver.Setup(r => r.ResolveAsync("\"{{secret:db:k}}\"", 3, It.IsAny<CancellationToken>())).ReturnsAsync("\"a\\\"key\"");

        return (new AiConnectionClient(provider, resolver.Object, recorder.Object, (budgets ?? new Mock<IAiBudgetGuard>()).Object, NullLoggerFactory.Instance), provider, recorder);
    }

    [Fact]
    public async Task Client_ShouldCallWithTheKeyAndRecordTheUsageWithItsPrices()
    {
        var (client, provider, recorder) = NewClient();
        var connection = Connection();

        await client.CompleteAsync(connection, new AiCompletionRequest { Prompt = "x" }, new AiCallContext { Operation = "test-op", UserName = "ada" });

        provider.Calls.Single().Connection.ApiKey.Should().Be("a\"key");
        recorder.Verify(r => r.RecordAsync(It.Is<AiUsage>(u => u.ProjectId == 3 && u.ConnectionId == connection.Id && u.InputTokens == 3 && u.OutputTokens == 2
                                                               && u.InputPricePerMillion == 1m && u.OutputPricePerMillion == 2m && u.Cost == 0.000007m
                                                               && u.Operation == "test-op" && u.UserName == "ada"), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Client_WithoutPrices_ShouldRecordAnUnknownCost()
    {
        var (client, _, recorder) = NewClient();
        var connection = Connection();
        connection.OutputPricePerMillion = null;

        await client.CompleteAsync(connection, new AiCompletionRequest { Prompt = "x" }, new AiCallContext());

        recorder.Verify(r => r.RecordAsync(It.Is<AiUsage>(u => u.Cost == null), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Client_ShouldReturnTheAnswerWhenRecordingFails()
    {
        var (client, _, recorder) = NewClient();

        recorder.Setup(r => r.RecordAsync(It.IsAny<AiUsage>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db down"));

        (await client.CompleteAsync(Connection(), new AiCompletionRequest { Prompt = "x" }, new AiCallContext())).Text.Should().Be("fake answer");
    }

    [Fact]
    public async Task Client_WithADisabledConnection_ShouldNotCall()
    {
        var (client, provider, _) = NewClient();
        var connection = Connection();
        connection.IsEnabled = false;

        var act = () => client.CompleteAsync(connection, new AiCompletionRequest { Prompt = "x" }, new AiCallContext());

        await act.Should().ThrowAsync<AiConnectionException>();
        provider.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Client_ShouldAskTheBudgetBeforeCalling()
    {
        var budgets = new Mock<IAiBudgetGuard>();
        var workflowId = Guid.NewGuid();

        budgets.Setup(b => b.EnsureAllowedAsync(3, workflowId, true, It.IsAny<CancellationToken>())).ThrowsAsync(new AiBudgetException("used up"));

        var (client, provider, recorder) = NewClient(budgets);
        var act = () => client.CompleteAsync(Connection(), new AiCompletionRequest { Prompt = "x" }, new AiCallContext { WorkflowId = workflowId });

        await act.Should().ThrowAsync<AiBudgetException>();
        provider.Calls.Should().BeEmpty();
        recorder.Invocations.Should().BeEmpty();
    }
}
