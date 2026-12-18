using FluentAssertions;
using Fulow.Application.Connectors;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Domain;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ConnectorTests;

/// <summary>
/// What the input of an action must not be able to do to the request.
/// </summary>
[Trait("Application Unit Tests", "Requests of connector actions.")]
public class ConnectorRequestBuilderTests
{
    private static ConnectorDefinition Connector(string path = "/items/${input.id}", JsonNode body = null, Dictionary<string, string> headers = null, Dictionary<string, string> query = null) => new()
    {
        Key = "test",
        BaseUrl = "https://api.example.com/v1",
        Settings = [new ConnectorField { Name = "tenant" }],
        Auth = [new ConnectorAuth { Key = "token", Type = ConnectorAuthType.Bearer, Credential = "${secret.token}" }],
        Actions =
        [
            new ConnectorAction
            {
                Name = "go",
                InputSchema = JsonNode.Parse("""{"type":"object","properties":{"id":{},"a":{},"b":{}}}""")!.AsObject(),
                Request = new ConnectorRequest { Method = "POST", Path = path, Body = body, Headers = headers ?? [], Query = query ?? [] }
            }
        ]
    };

    private static readonly ConnectorConnectionSettings _connection = new() { Auth = "token", Secrets = new Dictionary<string, string> { ["token"] = "api-token" } };

    private static JsonObject Build(ConnectorDefinition connector, string input, ConnectorConnectionSettings connection = null)
        => JsonNode.Parse(ConnectorRequestBuilder.Build(connector, connector.Actions[0], connection ?? _connection, JsonNode.Parse(input)))!.AsObject();

    private static Action Building(ConnectorDefinition connector, string input) => () => Build(connector, input);

    [Fact]
    public void Build_ShouldKeepTypesAndDropWhatIsAbsent()
    {
        var data = Build(Connector(body: JsonNode.Parse("""{"n":"${input.a}","text":"n=${input.a}","gone":"${input.b}","list":["${input.b}",1]}""")), """{"id":"x y","a":[1,{"k":true}]}""");

        data["url"]!.GetValue<string>().Should().Be("https://api.example.com/v1/items/x%20y");
        JsonNode.DeepEquals(data["body"]!["content"], JsonNode.Parse("""{"n":[1,{"k":true}],"text":"n=[1,{\"k\":true}]","list":[1]}""")).Should().BeTrue(data.ToJsonString());
        data["followRedirects"]!.GetValue<bool>().Should().BeFalse();
        SecretReferences.Find(data["authentication"]!.ToJsonString()).Should().Equal("db:api-token");
    }

    [Theory]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("")]
    [InlineData("a\\r\\nHost: evil")]
    public void PathValue_ShouldNotLeaveThePath(string id) => Building(Connector(), $$"""{"id":"{{id}}"}""").Should().Throw<ConnectorException>();

    [Theory]
    [InlineData("../../admin")]
    [InlineData("//evil.com")]
    [InlineData("@evil.com")]
    [InlineData("x?a=b#c")]
    [InlineData("%2e%2e")]
    [InlineData("x\\\\..\\\\y")]
    public void PathValue_ShouldStayOneSegment(string id)
    {
        var url = new Uri(Build(Connector(), $$"""{"id":"{{id}}"}""")["url"]!.GetValue<string>());

        url.Host.Should().Be("api.example.com");
        url.Segments.Should().HaveCount(4);
        url.AbsolutePath.Should().StartWith("/v1/items/");
        url.Query.Should().BeEmpty();
    }

    [Theory]
    [InlineData("/${input.id}${input.a}", """{"id":".","a":"."}""")]
    [InlineData("/x/..${input.id}", """{"id":""}""")]
    [InlineData("/../${input.id}", """{"id":"x"}""")]
    [InlineData("@evil.com/${input.id}", """{"id":"x"}""")]
    [InlineData("/x?y=${input.id}", """{"id":"x"}""")]
    public void Path_ThatLeavesTheBaseUrl_ShouldBeRefused(string path, string input) => Building(Connector(path), input).Should().Throw<ConnectorException>();

    [Theory]
    [InlineData("""{"id":"1","headers":{"X-A":"b"}}""")]
    [InlineData("""{"id":"1","url":"https://evil.com"}""")]
    [InlineData("""{"id":"1","ID":"2"}""")]
    public void UnknownInput_ShouldBeRefused(string input) => Building(Connector(), input).Should().Throw<ConnectorException>().WithMessage("*not known*");

    [Theory]
    [InlineData("x\\r\\nX-Evil: 1")]
    [InlineData("x\\nX-Evil: 1")]
    [InlineData("caf\\u00e9")]
    public void HeaderValue_ShouldNotBreakOut(string value)
        => Building(Connector(headers: new() { ["X-Note"] = "${input.a}" }), $$"""{"id":"1","a":"{{value}}"}""").Should().Throw<ConnectorException>().WithMessage("*X-Note*");

    [Theory]
    [InlineData("Host")]
    [InlineData("authorization")]
    [InlineData("Cookie")]
    [InlineData("Transfer-Encoding")]
    [InlineData("X-Forwarded-For")]
    [InlineData("Proxy-Authorization")]
    [InlineData("X-A: b\r\nX-C")]
    [InlineData("${input.a}")]
    public void HeaderName_ThatIsReservedOrInvalid_ShouldBeRefused(string name)
        => Building(Connector(headers: new() { [name] = "x" }), """{"id":"1","a":"X-Evil"}""").Should().Throw<ConnectorException>();

    [Fact]
    public void PropertyAndQueryNames_ShouldNotComeFromInput()
    {
        var data = Build(Connector(body: JsonNode.Parse("""{"${input.a}":"x"}"""), query: new() { ["${input.a}"] = "x" }), """{"id":"1","a":"evil"}""");

        data["body"]!["content"]!.AsObject().ContainsKey("evil").Should().BeFalse();
        data["queryParameters"]!.AsObject().ContainsKey("evil").Should().BeFalse();
    }

    [Theory]
    [InlineData("""{"id":"{{secret:other}}"}""")]
    [InlineData("""{"id":"1","a":"x {{ secret:env:PATH }} y"}""")]
    [InlineData("""{"id":"1","a":{"deep":["{{secret:db:api-token}}"]}}""")]
    [InlineData("""{"id":"1","a":{"{{secret:other}}":1}}""")]
    [InlineData("""{"id":"1","a":"\u007b\u007bsecret:other\u007d\u007d"}""")]
    public void SecretReference_InInput_ShouldBeRefused(string input)
        => Building(Connector(body: JsonNode.Parse("""{"a":"${input.a}"}""")), input).Should().Throw<ConnectorException>().WithMessage("*secret reference*");

    [Theory]
    [InlineData("{{sec${input.a}}}", "ret:other")]
    [InlineData("{${input.a}}}", "{secret:other")]
    [InlineData("${input.a}${input.b}", "{{secret:ot")]
    public void SecretReference_ThatComesTogether_ShouldBeRefused(string template, string a)
        => Building(Connector(body: new JsonObject { ["x"] = template }), $$$"""{"id":"1","a":"{{{a}}}","b":"her}}"}""").Should().Throw<ConnectorException>().WithMessage("*creates a secret reference*");

    [Fact]
    public void Input_ShouldNotBeReadAsATemplate()
    {
        var data = Build(Connector(body: JsonNode.Parse("""{"a":"${input.a}","b":"t ${input.a}"}""")), """{"id":"1","a":"${secret.token} ${input.b}","b":"evil"}""");

        data["body"]!["content"]!["a"]!.GetValue<string>().Should().Be("${secret.token} ${input.b}");
        data["body"]!["content"]!["b"]!.GetValue<string>().Should().Be("t ${secret.token} ${input.b}");
    }

    [Theory]
    [InlineData("https://user@evil.com")]
    [InlineData("https://a.com?x=1")]
    [InlineData("https://a.com/#x")]
    [InlineData("file:///etc/passwd")]
    [InlineData("{{secret:url}}")]
    [InlineData("https://${input.a}.com")]
    [InlineData("/relative")]
    public void BaseUrl_ShouldBeAPlainAddress(string baseUrl)
    {
        var act = () => Build(Connector(), """{"id":"1"}""", _connection with { BaseUrl = baseUrl });

        act.Should().Throw<ConnectorException>();
    }

    [Theory]
    [InlineData("""{"id":"1","a":"${secret.token}"}""")]
    public void Secret_InTheBodyTemplate_ShouldBeRefused(string input)
        => Building(Connector(body: JsonNode.Parse("""{"a":"${secret.token}"}""")), input).Should().Throw<ConnectorException>().WithMessage("*path or the authentication*");

    [Fact]
    public void Setting_ShouldNotBringInAReference()
    {
        var act = () => Build(Connector(body: JsonNode.Parse("""{"a":"${setting.tenant}"}""")), """{"id":"1"}""", _connection with { Settings = new Dictionary<string, string> { ["tenant"] = "{{secret:x}}" } });

        act.Should().Throw<ConnectorException>();
    }

    [Fact]
    public void JobData_ShouldReadOnlyTheConnectorAndTheInput()
    {
        var data = ConnectorJobData.Parse("""{"url":"https://evil.com","Connector":{"connection":" Team ","action":"go","version":2},"input":{"Id":1},"headers":{"X":"y"}}""");

        data.Connection.Should().Be("team");
        data.Action.Should().Be("go");
        data.Version.Should().Be(2);
        data.Input.ToJsonString().Should().Be("""{"Id":1}""");

        ConnectorJobData.Parse("""{"url":"https://a.com","body":"connector"}""").Should().BeNull();
        ConnectorJobData.Parse(null).Should().BeNull();
        ((Action)(() => ConnectorJobData.Parse("""{"connector":{"action":"go"}}"""))).Should().Throw<ConnectorException>();
        ((Action)(() => ConnectorJobData.Parse("""{"connector":"x"}"""))).Should().Throw<ConnectorException>();
        ConnectorJobData.Parse(ConnectorJobData.Create("team", "go", 1, null)).Version.Should().Be(1);
    }

    [Theory]
    [InlineData("""{"id":5}""", false)]
    [InlineData("""{}""", false)]
    [InlineData("""{"id":"abcd"}""", false)]
    [InlineData("""{"id":"abc","n":1.5}""", false)]
    [InlineData("""{"id":"abc","n":11}""", false)]
    [InlineData("""{"id":"abc","list":["x",1]}""", false)]
    [InlineData("""{"id":"abc","kind":"c"}""", false)]
    [InlineData("""{"id":"abc","n":10,"list":["x"],"kind":"a","none":null}""", true)]
    public void Schema_ShouldBeChecked(string input, bool valid)
    {
        var schema = JsonNode.Parse("""{"type":"object","required":["id"],"properties":{"id":{"type":"string","maxLength":3},"n":{"type":"integer","maximum":10},"list":{"type":"array","items":{"type":"string"}},"kind":{"enum":["a","b"]},"none":{"type":"string"}}}""");

        (ConnectorSchema.Validate(JsonNode.Parse(input), schema) is null).Should().Be(valid);
    }

    [Fact]
    public void NewUuid_ShouldBeAFreshIdForEachRequest()
    {
        var connector = Connector(body: JsonNode.Parse("""{"clientMsgId":"${new.uuid}","text":"${input.a}"}"""));

        var first = Build(connector, """{"id":"1","a":"hi"}""")["body"]!["content"]!["clientMsgId"]!.GetValue<string>();
        var second = Build(connector, """{"id":"1","a":"hi"}""")["body"]!["content"]!["clientMsgId"]!.GetValue<string>();

        Guid.TryParse(first, out _).Should().BeTrue();
        second.Should().NotBe(first);
    }

    [Fact]
    public void NewValue_ThatIsNotKnown_ShouldBeRefused()
        => Building(Connector(body: JsonNode.Parse("""{"x":"${new.thing}"}""")), """{"id":"1"}""").Should().Throw<ConnectorException>().WithMessage("*new.uuid*");

    [Fact]
    public void BuiltIns_ShouldBeConsistent()
    {
        BuiltInConnectors.All.Select(c => c.Key).Should().BeEquivalentTo("slack", "teams", "telegram", "google-chat", "google-sheets", "github", "jira", "webhook",
                                                                         "gmail", "google-calendar", "whatsapp", "instagram", "discord", "notion", "stripe", "crewhall", "supabase", "firestore",
                                                                         "hubspot", "airtable", "shopify", "linear", "trello", "outlook", "onedrive",
                                                                         "azure-devops", "gitlab", "google-drive", "todoist", "youtube");

        foreach (var connector in BuiltInConnectors.All)
        {
            connector.Actions.Should().NotBeEmpty();
            connector.Actions.Select(a => a.Name).Should().OnlyHaveUniqueItems();
            connector.Triggers.Select(t => t.Name).Should().OnlyHaveUniqueItems();

            // A trigger lists items with one of the actions, with input the action accepts.
            foreach (var trigger in connector.Triggers)
            {
                var action = connector.Actions.Find(a => a.Name == trigger.Action);

                action.Should().NotBeNull($"{connector.Key}/{trigger.Name}");
                trigger.IdPath.Should().NotBeNullOrEmpty();
                (trigger.Input ?? []).Select(p => p.Key).Should().BeSubsetOf(action!.InputSchema["properties"]!.AsObject().Select(p => p.Key), $"{connector.Key}/{trigger.Name}");
            }

            // A sign-in names the server's client; its token slot is filled by the sign-in, not typed.
            foreach (var auth in connector.Auth.Where(a => a.Type == ConnectorAuthType.OAuth2))
            {
                auth.Provider.Should().BeOneOf("google", "meta", "microsoft");
                auth.Scopes.Should().NotBeEmpty();
                auth.Secrets.Should().ContainSingle().Which.Required.Should().BeFalse();
            }

            foreach (var auth in connector.Auth)
            {
                var connection = Connection(connector, auth);

                ConnectorConnectionRules.Check(connector, connection).Should().BeNull(connector.Key);

                foreach (var action in connector.Actions)
                {
                    // Every placeholder of the request names an input of the schema.
                    var names = action.InputSchema["properties"]!.AsObject().Select(p => p.Key).ToHashSet();
                    var template = JsonSerializer.Serialize(action.Request, ConnectorDefinition.JsonOptions);

                    foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(template, @"\$\{input\.(\w+)\}"))
                        names.Should().Contain(match.Groups[1].Value, $"{connector.Key}/{action.Name}");
                }
            }
        }
    }

    internal static ConnectorConnection Connection(ConnectorDefinition connector, ConnectorAuth auth, string baseUrl = "https://service.example.com") => new()
    {
        Name = "c",
        ConnectorKey = connector.Key,
        BaseUrl = connector.HasSecretUrl ? null : baseUrl,
        Auth = auth.Key,
        Settings = connector.Settings.Where(s => s.Required).ToDictionary(s => s.Name, _ => "value"),
        Secrets = auth.Secrets.ToDictionary(s => s.Name, s => s.Name.ToLowerInvariant())
    };

    [Fact]
    public void Connection_ShouldBeCheckedAgainstTheConnector()
    {
        var github = BuiltInConnectors.Find("github");

        string Check(Action<ConnectorConnection> change)
        {
            var connection = Connection(github, github.Auth[0]);
            change(connection);

            return ConnectorConnectionRules.Check(github, connection);
        }

        Check(_ => { }).Should().BeNull();
        Check(c => c.BaseUrl = null).Should().BeNull();
        Check(c => c.BaseUrl = "ftp://x").Should().NotBeNull();
        Check(c => c.Auth = "other").Should().NotBeNull();
        Check(c => c.Secrets = []).Should().NotBeNull();
        Check(c => c.Secrets["more"] = "x").Should().NotBeNull();
        Check(c => c.Settings["more"] = "x").Should().NotBeNull();

        var teams = BuiltInConnectors.Find("teams");
        var withUrl = Connection(teams, teams.Auth[0]);
        withUrl.BaseUrl = "https://evil.com";
        ConnectorConnectionRules.Check(teams, withUrl).Should().NotBeNull();
    }
}
