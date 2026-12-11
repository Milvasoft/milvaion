using FluentAssertions;
using Milvaion.Application.Connectors;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ConnectorTests;

/// <summary>
/// Requests of connections that sign in with OAuth 2: the server refreshes the token, the worker gets only the access token.
/// </summary>
[Trait("Application Unit Tests", "Connector sign-in.")]
public class ConnectorSignInTests
{
    private static ConnectorDefinition Connector() => new()
    {
        Key = "test",
        BaseUrl = "https://api.example.com/v1",
        Auth =
        [
            new ConnectorAuth { Key = "token", Type = ConnectorAuthType.Bearer, Credential = "${secret.token}", Secrets = [new ConnectorField { Name = "token", Required = true }] },
            new ConnectorAuth { Key = "signIn", Type = ConnectorAuthType.OAuth2, Provider = "google", Scopes = ["s"], Secrets = [new ConnectorField { Name = "refreshToken" }] },
        ],
        Actions =
        [
            new ConnectorAction
            {
                Name = "go",
                InputSchema = JsonNode.Parse("""{"type":"object","properties":{"id":{}}}""")!.AsObject(),
                Request = new ConnectorRequest { Method = "GET", Path = "/items/${input.id}" }
            }
        ]
    };

    private static readonly ConnectorConnectionSettings _signedIn = new() { Auth = "signIn", Secrets = new Dictionary<string, string> { ["refreshToken"] = "connector-c-oauth" } };

    [Fact]
    public void SignIn_ShouldSendTheAccessTokenTheServerGot()
    {
        var connector = Connector();

        var data = JsonNode.Parse(ConnectorRequestBuilder.Build(connector, connector.Actions[0], _signedIn, JsonNode.Parse("""{"id":"1"}"""), accessToken: "ya29.access"))!.AsObject();

        data["authentication"]!["type"]!.GetValue<string>().Should().Be("Bearer");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be("ya29.access");

        // The refresh token stays with the server: the request names no secret.
        SecretReferences.Find(data.ToJsonString()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a b")]
    [InlineData("a\r\nX: y")]
    public void SignIn_WithoutAUsableToken_ShouldNotBeBuilt(string token)
    {
        var connector = Connector();

        var build = () => ConnectorRequestBuilder.Build(connector, connector.Actions[0], _signedIn, JsonNode.Parse("""{"id":"1"}"""), accessToken: token);

        build.Should().Throw<ConnectorException>().WithMessage("*not signed in*");
    }

    [Fact]
    public void Token_ShouldBeIgnoredByOtherSchemes()
    {
        var connector = Connector();
        var connection = new ConnectorConnectionSettings { Auth = "token", Secrets = new Dictionary<string, string> { ["token"] = "api-token" } };

        var data = JsonNode.Parse(ConnectorRequestBuilder.Build(connector, connector.Actions[0], connection, JsonNode.Parse("""{"id":"1"}"""), accessToken: "ignored"))!.AsObject();

        data.ToJsonString().Should().NotContain("ignored");
        SecretReferences.Find(data.ToJsonString()).Should().Equal("db:api-token");
    }

    [Fact]
    public void SignIn_ShouldNotNeedItsSlotToBeSaved()
    {
        var connector = Connector();
        var connection = new Milvaion.Domain.ConnectorConnection { Name = "c", ConnectorKey = "test", Auth = "signIn", Settings = [], Secrets = [] };

        ConnectorConnectionRules.Check(connector, connection).Should().BeNull();
    }

    [Fact]
    public void OAuthClient_ShouldKnowTheAddressesOfGoogleAndMeta()
    {
        var google = new ConnectorOAuthClient { ClientId = "id", ClientSecret = "secret" }.WithDefaults("google");
        var meta = new ConnectorOAuthClient { ClientId = "id", TokenUrl = "https://login.example.com/token" }.WithDefaults("META");

        google.AuthorizeUrl.Should().Be("https://accounts.google.com/o/oauth2/v2/auth");
        google.TokenUrl.Should().Be("https://oauth2.googleapis.com/token");
        google.AccountProperty.Should().Be("email");
        google.ClientSecret.Should().Be("secret");

        meta.TokenUrl.Should().Be("https://login.example.com/token");
        meta.AuthorizeUrl.Should().StartWith("https://www.facebook.com/");

        new ConnectorOAuthClient().WithDefaults("other").TokenUrl.Should().BeNull();
    }

    [Fact]
    public void BuiltIns_ShouldOfferASignInForGoogleAndMeta()
    {
        foreach (var (key, provider) in new[] { ("gmail", "google"), ("google-calendar", "google"), ("instagram", "meta"), ("whatsapp", "meta") })
        {
            var auth = BuiltInConnectors.Find(key)!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2);

            auth.Should().NotBeNull(key);
            auth!.Provider.Should().Be(provider);
        }

        // Google gives a refresh token only for offline access, and again only with consent.
        BuiltInConnectors.Find("gmail")!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2)!.AuthorizeParams.Should().Contain("access_type", "offline");
    }
}
