using FluentAssertions;
using Milvaion.Application.Connectors;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ConnectorTests;

[Trait("Application Unit Tests", "Import of OpenAPI documents.")]
public class OpenApiImporterTests
{
    private const string _petstore = """
    {
      "openapi": "3.0.3",
      "info": { "title": "Pet Store", "description": "Pets." },
      "servers": [ { "url": "https://{region}.pets.example.com/v2/", "variables": { "region": { "default": "eu" } } } ],
      "components": {
        "securitySchemes": {
          "key": { "type": "apiKey", "in": "header", "name": "X-Pet-Key" },
          "badKey": { "type": "apiKey", "in": "header", "name": "Authorization" },
          "login": { "type": "http", "scheme": "basic" },
          "oauth": { "type": "oauth2", "flows": {} }
        },
        "parameters": { "petId": { "name": "petId", "in": "path", "required": true, "schema": { "type": "integer" } } },
        "schemas": {
          "Pet": { "type": "object", "required": ["name"], "properties": { "name": { "type": "string" }, "tag": { "$ref": "#/components/schemas/Tag" }, "parent": { "$ref": "#/components/schemas/Pet" } } },
          "Tag": { "type": "string", "enum": ["dog", "cat"] }
        }
      },
      "paths": {
        "/pets/{petId}": {
          "parameters": [ { "$ref": "#/components/parameters/petId" } ],
          "get": {
            "operationId": "getPet",
            "parameters": [ { "name": "fields", "in": "query", "schema": { "type": "string" } }, { "name": "Host", "in": "header" }, { "name": "X-Trace", "in": "header" } ],
            "responses": { "200": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Pet" } } } } }
          },
          "put": { "operationId": "getPet", "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Pet" } } } } }
        },
        "/pets": { "post": { "summary": "Add", "requestBody": { "content": { "application/x-www-form-urlencoded": { "schema": { "type": "object" } } } } } }
      }
    }
    """;

    [Fact]
    public void Import_ShouldMakeAnActionOfEveryOperation()
    {
        var connector = OpenApiImporter.Import(_petstore, "pets");

        connector.Name.Should().Be("Pet Store");
        connector.BaseUrl.Should().Be("https://eu.pets.example.com/v2");
        connector.Auth.Select(a => a.Key).Should().Equal("none", "key", "login", "oauth");
        connector.Auth.Single(a => a.Key == "key").KeyName.Should().Be("X-Pet-Key");
        connector.Actions.Select(a => a.Name).Should().Equal("getPet", "getPet_2", "post_pets");

        var get = connector.Actions[0];
        get.Request.Path.Should().Be("/pets/${input.petId}");
        get.Request.Query.Should().ContainKey("fields");
        get.Request.Headers.Keys.Should().Equal("X-Trace");
        get.InputSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()).Should().Equal("petId");
        get.OutputSchema!["properties"]!["tag"]!["enum"]!.AsArray().Should().HaveCount(2);
        get.OutputSchema["properties"]!["parent"]!.AsObject().Should().BeEmpty("a schema that contains itself stays open");

        connector.Actions[1].InputSchema["required"]!.AsArray().Select(r => r!.GetValue<string>()).Should().Contain("body");
        connector.Actions[2].Request.BodyType.Should().Be(ConnectorBodyType.Form);
    }

    [Fact]
    public void ImportedAction_ShouldBuildARequest()
    {
        var connector = OpenApiImporter.Import(_petstore, "pets");
        var connection = new ConnectorConnectionSettings { BaseUrl = connector.BaseUrl, Auth = "key", Secrets = new Dictionary<string, string> { ["key"] = "pet-key" } };

        var data = JsonNode.Parse(ConnectorRequestBuilder.Build(connector, connector.Actions[1], connection, JsonNode.Parse("""{"petId":7,"body":{"name":"Rex"}}""")))!;

        data["url"]!.GetValue<string>().Should().Be("https://eu.pets.example.com/v2/pets/7");
        data["method"]!.GetValue<string>().Should().Be("PUT");
        data["authentication"]!["keyName"]!.GetValue<string>().Should().Be("X-Pet-Key");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be("{{secret:db:pet-key}}");
    }

    [Theory]
    [InlineData("https://evil.com/schemas.json#/Pet")]
    [InlineData("other.json#/Pet")]
    [InlineData("//evil.com/x")]
    [InlineData("file:///etc/passwd")]
    public void RemoteReference_ShouldBeRefused(string reference)
    {
        var document = Document($$"""{ "post": { "requestBody": { "content": { "application/json": { "schema": { "$ref": "{{reference}}" } } } } } }""");

        Importing(document).Should().Throw<OpenApiImportException>().WithMessage("*outside the document*");
    }

    [Fact]
    public void ReferenceExplosion_ShouldBeStopped()
    {
        // Each level refers to the one below ten times: 10^8 nodes once inlined.
        var schemas = new StringBuilder();

        for (var i = 0; i < 8; i++)
            schemas.Append($$"""
                "L{{i}}": { "type": "array", "items": [ {{string.Join(",", Enumerable.Repeat($$"""{ "$ref": "#/components/schemas/L{{i + 1}}" }""", 10))}} ] },
                """);

        schemas.Append("\"L8\": { \"type\": \"string\" }");

        var document = $$"""
            { "openapi": "3.1.0", "info": { "title": "x" }, "components": { "schemas": { {{schemas}} } },
              "paths": { "/a": { "post": { "requestBody": { "content": { "application/json": { "schema": { "$ref": "#/components/schemas/L0" } } } } } } } }
            """;

        Importing(document).Should().Throw<OpenApiImportException>().WithMessage("*more than*");
    }

    [Fact]
    public void DeepDocument_ShouldBeRefused()
    {
        var deep = string.Concat(Enumerable.Repeat("{\"a\":", 100)) + "1" + new string('}', 100);

        Importing($$"""{ "openapi": "3.0.0", "info": {}, "x": {{deep}} }""").Should().Throw<OpenApiImportException>().WithMessage("*deeper than*");
    }

    [Fact]
    public void LargeDocument_ShouldBeRefused()
        => Importing($$"""{ "openapi": "3.0.0", "x": "{{new string('a', OpenApiImporter.MaxDocumentBytes)}}" }""").Should().Throw<OpenApiImportException>().WithMessage("*5 MB*");

    [Fact]
    public void TooManyOperations_ShouldBeRefused()
    {
        var paths = string.Join(",", Enumerable.Range(0, OpenApiImporter.MaxOperations + 1).Select(i => $$"""
            "/p{{i}}": { "get": {} }
            """));

        Importing($$"""{ "openapi": "3.0.0", "info": {}, "paths": { {{paths}} } }""").Should().Throw<OpenApiImportException>().WithMessage("*operations*");
    }

    [Theory]
    [InlineData("""{"swagger":"2.0"}""", "*OpenAPI 3*")]
    [InlineData("openapi: 3.0.0", "*not JSON*")]
    [InlineData("""{"openapi":"3.0.0","openapi":"3.1.0"}""", "*not JSON*")]
    [InlineData("""{"openapi":"3.0.0","paths":{}}""", "*no operations*")]
    [InlineData("""{"openapi":"3.0.0","paths":{"/a/{id}":{"get":{}}}}""", "*not described*")]
    [InlineData("""{"openapi":"3.0.0","paths":{"/a/../b":{"get":{}}}}""", "*not valid*")]
    [InlineData("""{"openapi":"3.0.0","paths":{"/a/${secret.x}":{"get":{}}}}""", "*not valid*")]
    [InlineData("""{"openapi":"3.0.0","paths":{"/a":{"$ref":"#/paths/~1a"}}}""", "*points to itself*")]
    [InlineData("""{"openapi":"3.0.0","paths":{"/a":{"$ref":"#/nothing"}}}""", "*points to nothing*")]
    public void InvalidDocument_ShouldBeRefused(string document, string message) => Importing(document).Should().Throw<OpenApiImportException>().WithMessage(message);

    [Theory]
    [InlineData("slack")]
    [InlineData("Upper")]
    [InlineData("")]
    [InlineData("a b")]
    public void Key_ThatIsTakenOrInvalid_ShouldBeRefused(string key) => ((Action)(() => OpenApiImporter.Import(_petstore, key))).Should().Throw<OpenApiImportException>();

    [Fact]
    public void ServerWithoutAnAbsoluteAddress_ShouldLeaveTheBaseUrlToTheConnection()
        => OpenApiImporter.Import(_petstore.Replace("https://{region}.pets.example.com/v2/", "/api"), "pets").BaseUrl.Should().BeNull();

    private static string Document(string pathItem) => $$"""{ "openapi": "3.0.0", "info": { "title": "x" }, "paths": { "/a": {{pathItem}} } }""";

    private static Action Importing(string document) => () => OpenApiImporter.Import(document, "imported");
}
