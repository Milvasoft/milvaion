using FluentAssertions;
using Milvaion.Ai;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Ai;
using Milvaion.Infrastructure.Services.Messaging;
using Milvasoft.Milvaion.Sdk.Domain;
using Moq;
using System.Text.Json;

namespace Milvaion.UnitTests.InfrastructureTests.Ai;

[Trait("Infrastructure Unit Tests", "AI connections in job data at dispatch.")]
public class AiJobConnectionExpanderTests
{
    private static AiConnection Connection() => new() { Name = "claude", Provider = AiConnectionProvider.Anthropic, DefaultModel = "test-model", Models = ["other"], SecretName = "ai-key", IsEnabled = true };

    [Theory]
    [InlineData(null)]
    [InlineData("not json connection")]
    [InlineData("[\"connection\"]")]
    [InlineData("""{"prompt":"connection"}""")]
    [InlineData("""{"connection":" "}""")]
    [InlineData("""{"connection":5}""")]
    public void DataWithoutAConnectionName_ShouldBeLeftAlone(string jobData) => AiJobConnectionExpander.ParseNamingData(jobData, out _).Should().BeNull();

    [Fact]
    public void Expand_ShouldAddSettingsWithAReferenceToTheKey()
    {
        var data = AiJobConnectionExpander.ParseNamingData("""{"Connection":" Claude ","prompt":"hi {{name}}"}""", out var name);

        name.Should().Be("claude");

        var expanded = AiJobConnectionExpander.Expand(data, Connection());

        SecretReferences.Find(expanded).Should().Equal("db:ai-key");

        // As the worker reads it.
        var read = JsonSerializer.Deserialize<AiJobConnection>(expanded, Milvasoft.Milvaion.Sdk.Worker.Options.ConstantJsonOptions.PropNameCaseInsensitive);

        read.ResolvedConnection.Type.Should().Be(AiProviderType.Anthropic);
        read.ResolvedConnection.DefaultModel.Should().Be("test-model");
        read.ResolvedConnection.Models.Should().Equal("other");
        JsonDocument.Parse(expanded).RootElement.GetProperty("prompt").GetString().Should().Be("hi {{name}}");
    }

    [Fact]
    public void Expand_WithoutAConnection_ShouldDropTypedInSettings()
    {
        var data = AiJobConnectionExpander.ParseNamingData("""{"connection":"x","ResolvedConnection":{"baseUrl":"http://elsewhere.test"}}""", out _);

        AiJobConnectionExpander.Expand(data, null).Should().NotContain("elsewhere");
    }

    [Fact]
    public void Expand_WithADisabledConnection_ShouldThrow()
    {
        var connection = Connection();
        connection.IsEnabled = false;

        var act = () => AiJobConnectionExpander.Expand(AiJobConnectionExpander.ParseNamingData("""{"connection":"claude"}""", out _), connection);

        act.Should().Throw<AiConnectionException>().WithMessage("*'claude' is disabled*");
    }

    [Fact]
    public async Task Builder_ShouldResolveTheExpandedCopyAndKeepTheTemplate()
    {
        const string stored = """{"connection":"claude"}""";
        const string expanded = """{"connection":"claude","resolvedConnection":{"apiKey":"{{secret:db:ai-key}}"}}""";
        var job = new ScheduledJob { JobNameInWorker = AiJobConnection.JobName, JobData = stored };
        var occurrenceId = Guid.NewGuid();

        var expander = new Mock<IAiJobConnectionExpander>();
        var resolver = new Mock<ISecretResolver>();
        var templates = new Mock<ISecretTemplateStore>();

        expander.Setup(e => e.ExpandAsync(job, occurrenceId, It.IsAny<CancellationToken>())).ReturnsAsync(new AiJobExpansion(expanded, 7));
        resolver.Setup(r => r.ResolveAsync(expanded, 7, It.IsAny<CancellationToken>())).ReturnsAsync(expanded.Replace("{{secret:db:ai-key}}", "the-key"));

        var body = await new JobMessageBodyBuilder(resolver.Object, templates.Object, expander.Object).BuildAsync(job, occurrenceId, CancellationToken.None);

        JsonDocument.Parse(body).RootElement.GetProperty("jobData").GetString().Should().Contain("the-key");
        job.JobData.Should().Be(stored, "the job object is never changed");
        templates.Verify(t => t.SaveAsync(occurrenceId, stored, It.IsAny<CancellationToken>()), Times.Once);
    }
}
