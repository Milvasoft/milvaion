using FluentAssertions;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Domain;
using Milvaion.Domain.Enums;

namespace Milvaion.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "AI connections: validation and mapping.")]
public class AiConnectionTests
{
    private static CreateAiConnectionCommand Valid() => new() { Name = "claude", Provider = AiConnectionProvider.Anthropic, DefaultModel = "test-model", SecretName = "ai-key" };

    private static bool IsValid(CreateAiConnectionCommand command) => new CreateAiConnectionCommandValidator().Validate(command).IsValid;

    [Fact]
    public void ValidConnection_ShouldPass() => IsValid(Valid()).Should().BeTrue();

    [Theory]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("a:b")]
    public void Name_ShouldFollowTheSecretNameRules(string name) => IsValid(Valid() with { Name = name }).Should().BeFalse();

    [Theory]
    [InlineData(AiConnectionProvider.Anthropic)]
    [InlineData(AiConnectionProvider.OpenAI)]
    [InlineData(AiConnectionProvider.Gemini)]
    public void SecretName_ShouldBeRequired(AiConnectionProvider provider) => IsValid(Valid() with { Provider = provider, SecretName = null }).Should().BeFalse();

    [Fact]
    public void OpenAICompatible_ShouldNeedABaseUrlButNoSecret()
    {
        IsValid(Valid() with { Provider = AiConnectionProvider.OpenAICompatible, SecretName = null, BaseUrl = null }).Should().BeFalse();
        IsValid(Valid() with { Provider = AiConnectionProvider.OpenAICompatible, SecretName = null, BaseUrl = "http://ollama:11434/v1" }).Should().BeTrue();
    }

    [Theory]
    [InlineData("ftp://host")]
    [InlineData("host/v1")]
    [InlineData("https://user:pass@host")]
    public void BaseUrl_ShouldBePlainHttp(string url) => IsValid(Valid() with { BaseUrl = url }).Should().BeFalse();

    [Fact]
    public void Prices_CannotBeNegative() => IsValid(Valid() with { InputPricePerMillion = -1 }).Should().BeFalse();

    [Fact]
    public void ProviderValues_ShouldMatchTheClientsTypes()
        => Enum.GetValues<AiConnectionProvider>().Select(p => (p.ToString(), (int)p))
               .Should().BeEquivalentTo(Enum.GetValues<AiProviderType>().Select(t => (t.ToString(), (int)t)));

    [Fact]
    public void ApplyTo_ShouldTrimAndNormalize()
    {
        var connection = new AiConnection();

        (Valid() with { SecretName = " AI-Key ", BaseUrl = " ", DefaultModel = " m ", Models = ["a", " a", "", "b"] }).ApplyTo(connection);

        connection.SecretName.Should().Be("ai-key");
        connection.BaseUrl.Should().BeNull();
        connection.DefaultModel.Should().Be("m");
        connection.Models.Should().Equal("a", "b");
        connection.KeyReference().Should().Be("{{secret:db:ai-key}}");
        new AiConnection().KeyReference().Should().BeNull();
    }
}
