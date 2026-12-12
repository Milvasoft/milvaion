using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// Form, chat and endpoint triggers: their settings, how an endpoint matches requests, and what is answered.
/// </summary>
[Trait("Application Unit Tests", "Form, chat and endpoint trigger unit tests.")]
public class WorkflowPageAndEndpointTests
{
    [Fact]
    public void Page_ShouldKeepOnlyTheSettingsOfItsKind()
    {
        var json = JsonNode.Parse("""{"title":" Support ","welcome":"Hi","submitLabel":"Send","messageField":"question"}""");

        var chat = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Chat, json, out var errors);

        errors.Should().BeEmpty();
        chat.Title.Should().Be("Support");
        chat.Welcome.Should().Be("Hi");
        chat.SubmitLabel.Should().BeNull();
        chat.MessageKey.Should().Be("question");
        chat.SessionKey.Should().Be("session");

        var form = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Form, json, out errors);

        errors.Should().BeEmpty();
        form.SubmitLabel.Should().Be("Send");
        form.Welcome.Should().BeNull();
        form.MessageField.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"messageField":"bad field"}""", "messageField")]
    [InlineData("""{"messageField":"x","sessionField":"x"}""", "sessionField")]
    [InlineData("""{"allowedOrigins":["https://example.com/path"]}""", "allowedOrigins")]
    [InlineData("""{"unknown":1}""", "cannot be read")]
    public void Page_ShouldRefuseWrongSettings(string json, string expected)
    {
        WorkflowTriggerPage.Parse(WorkflowTriggerKind.Chat, JsonNode.Parse(json), out var errors).Should().BeNull();

        errors.Should().Contain(e => e.Contains(expected));
    }

    [Fact]
    public void Page_ShouldReadTheReply()
    {
        var page = new WorkflowTriggerPage();

        page.ReadReply(new JsonObject { ["bot"] = new JsonObject { ["text"] = "Hello" } }).Should().Be("Hello");
        page.ReadReply(new JsonObject { ["bot"] = "Plain" }).Should().Be("Plain");
        page.ReadReply([]).Should().BeNull();
        new WorkflowTriggerPage { ReplyField = "answer" }.ReadReply(new JsonObject { ["x"] = new JsonObject { ["answer"] = "A" } }).Should().Be("A");
    }

    [Theory]
    [InlineData(WorkflowTriggerKind.Webhook, true)]
    [InlineData(WorkflowTriggerKind.Form, true)]
    [InlineData(WorkflowTriggerKind.Chat, true)]
    [InlineData(WorkflowTriggerKind.Endpoint, false)]
    [InlineData(WorkflowTriggerKind.Polling, false)]
    public void HasToken_ShouldBeTrueForAddressedKinds(WorkflowTriggerKind kind, bool expected)
    {
        WorkflowTriggerPage.HasToken(kind).Should().Be(expected);
    }

    [Fact]
    public void Endpoint_ShouldMatchItsMethodAndPath()
    {
        var endpoint = WorkflowEndpoint.Parse(JsonNode.Parse("""{"method":"get","path":"/orders/{id}/items/"}"""), out var errors);

        errors.Should().BeEmpty();
        endpoint.Method.Should().Be("GET");
        endpoint.Path.Should().Be("orders/{id}/items");

        endpoint.TryMatch("GET", ["Orders", "42%20a", "items"], out var parameters).Should().BeTrue();
        parameters.Should().ContainKey("id").WhoseValue.Should().Be("42 a");

        endpoint.TryMatch("POST", ["orders", "42", "items"], out _).Should().BeFalse();
        endpoint.TryMatch("GET", ["orders", "42"], out _).Should().BeFalse();
        endpoint.TryMatch("GET", ["users", "42", "items"], out _).Should().BeFalse();
    }

    [Fact]
    public void Endpoint_ShapeShouldIgnoreParameterNames()
    {
        var a = WorkflowEndpoint.Parse(JsonNode.Parse("""{"method":"GET","path":"orders/{id}"}"""), out _);
        var b = WorkflowEndpoint.Parse(JsonNode.Parse("""{"method":"GET","path":"Orders/{orderId}"}"""), out _);
        var c = WorkflowEndpoint.Parse(JsonNode.Parse("""{"method":"POST","path":"orders/{id}"}"""), out _);

        a.Shape.Should().Be(b.Shape);
        a.Shape.Should().NotBe(c.Shape);
    }

    [Theory]
    [InlineData("""{"method":"HEAD","path":"x"}""", "method")]
    [InlineData("""{"method":"GET"}""", "path")]
    [InlineData("""{"method":"GET","path":"{id}/x"}""", "fixed segment")]
    [InlineData("""{"method":"GET","path":"a/{id}/{id}"}""", "once")]
    [InlineData("""{"method":"GET","path":"a b"}""", "segments")]
    [InlineData("""{"method":"GET","path":"a","responseField":"x y"}""", "responseField")]
    public void Endpoint_ShouldRefuseWrongSettings(string json, string expected)
    {
        WorkflowEndpoint.Parse(JsonNode.Parse(json), out var errors).Should().BeNull();

        errors.Should().Contain(e => e.Contains(expected));
    }

    [Fact]
    public void Endpoint_ShouldAnswerWithTheChosenResult()
    {
        var single = new JsonObject { ["search"] = new JsonObject { ["results"] = new JsonArray(1, 2), ["query"] = "q" } };

        new WorkflowEndpoint { ResponseField = "results" }.ReadResponse(single)!.AsArray().Should().HaveCount(2);
        new WorkflowEndpoint().ReadResponse(single)!["query"]!.GetValue<string>().Should().Be("q");

        var two = new JsonObject { ["a"] = 1, ["b"] = 2 };

        new WorkflowEndpoint { ResponseField = "results" }.ReadResponse(two)!.AsObject().Should().HaveCount(2);
    }
}
