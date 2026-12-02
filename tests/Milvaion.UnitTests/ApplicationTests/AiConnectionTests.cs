using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Moq;
using System.Security.Claims;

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

    private static AiConnection Stored() => new() { Id = Guid.NewGuid(), Name = "claude", Provider = AiConnectionProvider.OpenAI, BaseUrl = "https://proxy.test/v1", DefaultModel = "m", SecretName = "ai-key" };

    private static UpdateAiConnectionCommand Unchanged(AiConnection c) => new() { Id = c.Id, Provider = c.Provider, BaseUrl = c.BaseUrl, DefaultModel = "new-model", SecretName = c.SecretName };

    private static IHttpContextAccessor Caller(params string[] permissions) => new HttpContextAccessor
    {
        HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(permissions.Select(p => new Claim(ClaimTypes.Role, p)), "test")) }
    };

    [Theory]
    [InlineData(PermissionCatalog.SecretManagement.Update, true)]
    [InlineData(PermissionCatalog.App.SuperAdmin, true)]
    [InlineData(PermissionCatalog.AiConnectionManagement.Update, false)]
    [InlineData(PermissionCatalog.SecretManagement.Create, false)]
    public void CanChooseSecretTarget_ShouldNeedSecretUpdate(string permission, bool expected) => Caller(permission).CanChooseSecretTarget().Should().Be(expected);

    [Fact]
    public void CanChooseSecretTarget_OutsideARequest_ShouldBeFalse() => new HttpContextAccessor { HttpContext = null }.CanChooseSecretTarget().Should().BeFalse();

    [Fact]
    public void ChangesSecretTarget_ShouldIgnoreSpellingAndOtherFields()
    {
        var stored = Stored();

        (Unchanged(stored) with { SecretName = " AI-KEY ", BaseUrl = " https://proxy.test/v1 ", IsEnabled = false, Models = ["x"] }).ChangesSecretTarget(stored).Should().BeFalse();
        (Unchanged(stored) with { SecretName = "other" }).ChangesSecretTarget(stored).Should().BeTrue();
        (Unchanged(stored) with { BaseUrl = null }).ChangesSecretTarget(stored).Should().BeTrue();
        (Unchanged(stored) with { Provider = AiConnectionProvider.Anthropic }).ChangesSecretTarget(stored).Should().BeTrue();
    }

    [Theory]
    [InlineData("baseUrl")]
    [InlineData("secret")]
    [InlineData("provider")]
    public async Task Update_WithoutTheSecretPermission_ShouldNotChangeTheSecretTarget(string field)
    {
        var stored = Stored();
        var request = Unchanged(stored);

        request = field switch
        {
            "baseUrl" => request with { BaseUrl = "https://elsewhere.test" },
            "secret" => request with { SecretName = "other" },
            _ => request with { Provider = AiConnectionProvider.Gemini }
        };

        var (response, connections, secrets) = await UpdateAsync(stored, request, Caller(PermissionCatalog.AiConnectionManagement.Update));

        response.IsSuccess.Should().BeFalse();
        response.Messages.Should().Contain(m => m.Message.Contains(PermissionCatalog.SecretManagement.Update));
        connections.Invocations.Should().NotContain(i => i.Method.Name == "UpdateAsync");
        secrets.Invocations.Should().BeEmpty("the answer must not tell which secrets exist");
        stored.BaseUrl.Should().Be("https://proxy.test/v1");
    }

    [Fact]
    public async Task Update_OfOtherFields_ShouldNotNeedTheSecretPermission()
    {
        var stored = Stored();

        var (response, connections, _) = await UpdateAsync(stored, Unchanged(stored), Caller(PermissionCatalog.AiConnectionManagement.Update));

        response.IsSuccess.Should().BeTrue();
        stored.DefaultModel.Should().Be("new-model");
        connections.Invocations.Should().Contain(i => i.Method.Name == "UpdateAsync");
    }

    [Fact]
    public async Task Create_WithoutTheSecretPermission_ShouldBeRefused()
    {
        var connections = new Mock<IMilvaionRepositoryBase<AiConnection>>();
        var secrets = new Mock<IMilvaionRepositoryBase<ProjectSecret>>();

        var response = await new CreateAiConnectionCommandHandler(connections.Object, secrets.Object, Mock.Of<IProjectContext>(), Caller(PermissionCatalog.AiConnectionManagement.Create))
            .Handle(Valid(), CancellationToken.None);

        response.IsSuccess.Should().BeFalse();
        response.Messages.Should().Contain(m => m.Message.Contains(PermissionCatalog.SecretManagement.Update));
        connections.Invocations.Should().BeEmpty();
        secrets.Invocations.Should().BeEmpty();
    }

    private static async Task<(Milvasoft.Components.Rest.MilvaResponse.Response<Guid> Response, Mock<IMilvaionRepositoryBase<AiConnection>> Connections, Mock<IMilvaionRepositoryBase<ProjectSecret>> Secrets)> UpdateAsync(AiConnection stored, UpdateAiConnectionCommand request, IHttpContextAccessor caller)
    {
        var connections = new Mock<IMilvaionRepositoryBase<AiConnection>>();
        var secrets = new Mock<IMilvaionRepositoryBase<ProjectSecret>>();

        connections.SetReturnsDefault(Task.FromResult(stored));
        secrets.SetReturnsDefault(Task.FromResult(new ProjectSecret { Id = Guid.NewGuid() }));

        var response = await new UpdateAiConnectionCommandHandler(connections.Object, secrets.Object, caller).Handle(request, CancellationToken.None);

        return (response, connections, secrets);
    }
}
