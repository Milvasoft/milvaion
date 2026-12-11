using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Webhooks of Meta, Stripe and GitHub: their signatures and how their bodies become runs.
/// </summary>
public class WebhookPresetTests
{
    private static readonly DateTimeOffset _now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);

    private static string Hex(string secret, string text) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void HubSignature_ShouldMatchTheBodyAndTheSecret()
    {
        var body = Encoding.UTF8.GetBytes("""{"a":1}""");
        var signature = "sha256=" + Hex("app-secret", """{"a":1}""");

        WebhookPresets.IsValidHubSignature("app-secret", signature, body).Should().BeTrue();
        WebhookPresets.IsValidHubSignature("app-secret", signature.ToUpperInvariant().Replace("SHA256=", "sha256="), body).Should().BeTrue();
        WebhookPresets.IsValidHubSignature("other", signature, body).Should().BeFalse();
        WebhookPresets.IsValidHubSignature("app-secret", signature, Encoding.UTF8.GetBytes("""{"a":2}""")).Should().BeFalse();
        WebhookPresets.IsValidHubSignature("app-secret", signature[7..], body).Should().BeFalse();
        WebhookPresets.IsValidHubSignature("app-secret", "sha256=zz", body).Should().BeFalse();
        WebhookPresets.IsValidHubSignature("app-secret", null, body).Should().BeFalse();
        WebhookPresets.IsValidHubSignature(null, signature, body).Should().BeFalse();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(-300, true)]
    [InlineData(-301, false)]
    [InlineData(301, false)]
    public void StripeSignature_ShouldBeRecent(int offset, bool valid)
    {
        const string body = """{"id":"evt_1"}""";
        var t = _now.ToUnixTimeSeconds() + offset;
        var header = $"t={t},v1={Hex("whsec_x", $"{t}.{body}")}";

        WebhookPresets.IsValidStripeSignature("whsec_x", header, Encoding.UTF8.GetBytes(body), _now).Should().Be(valid);
    }

    [Fact]
    public void StripeSignature_ShouldAcceptAnyOfItsSignatures()
    {
        const string body = """{"id":"evt_1"}""";
        var t = _now.ToUnixTimeSeconds();
        var good = Hex("whsec_new", $"{t}.{body}");

        WebhookPresets.IsValidStripeSignature("whsec_new", $"t={t},v1={new string('0', 64)},v1={good},v0=abc", Encoding.UTF8.GetBytes(body), _now).Should().BeTrue();
        WebhookPresets.IsValidStripeSignature("whsec_old", $"t={t},v1={good}", Encoding.UTF8.GetBytes(body), _now).Should().BeFalse();
        WebhookPresets.IsValidStripeSignature("whsec_new", $"v1={good}", Encoding.UTF8.GetBytes(body), _now).Should().BeFalse();
        WebhookPresets.IsValidStripeSignature("whsec_new", $"t={t}", Encoding.UTF8.GetBytes(body), _now).Should().BeFalse();
    }

    [Fact]
    public void Meta_ShouldStartOneRunPerChange()
    {
        var body = JsonNode.Parse("""
            {"object":"whatsapp_business_account","entry":[
              {"id":"1","time":10,"changes":[{"field":"messages","value":{"messages":[{"id":"wamid.1"}]}},{"field":"statuses","value":{"s":1}}]},
              {"id":"2","time":11,"changes":[{"field":"messages","value":{"messages":[{"id":"wamid.2"}]}}]}]}
            """);

        var events = WebhookPresets.EventsOf(WebhookPresets.Meta, body, _ => null);

        events.Select(e => e.Name).Should().Equal("messages", "statuses", "messages");
        events.Select(e => e.Key).Should().OnlyHaveUniqueItems();
        events[0].Input["object"]!.GetValue<string>().Should().Be("whatsapp_business_account");
        events[0].Input["entryId"]!.GetValue<string>().Should().Be("1");
        events[2].Input["value"]!["messages"]![0]!["id"]!.GetValue<string>().Should().Be("wamid.2");

        // The same change sent again is the same event.
        WebhookPresets.EventsOf(WebhookPresets.Meta, body, _ => null)[0].Key.Should().Be(events[0].Key);
    }

    [Fact]
    public void Stripe_ShouldBeOneEventByItsId()
    {
        var events = WebhookPresets.EventsOf(WebhookPresets.Stripe, JsonNode.Parse("""{"id":"evt_9","type":"invoice.paid","data":{"object":{}}}"""), _ => null);

        events.Should().ContainSingle();
        events[0].Key.Should().Be("stripe:evt_9");
        events[0].Name.Should().Be("invoice.paid");

        var notAnEvent = () => WebhookPresets.EventsOf(WebhookPresets.Stripe, JsonNode.Parse("[]"), _ => null);
        notAnEvent.Should().Throw<FormatException>();
    }

    [Fact]
    public void GitHub_ShouldUseItsEventAndDeliveryHeaders()
    {
        var headers = new Dictionary<string, string> { ["X-GitHub-Event"] = "issues", ["X-GitHub-Delivery"] = "d-1" };

        var events = WebhookPresets.EventsOf(WebhookPresets.GitHub, JsonNode.Parse("""{"action":"opened","issue":{"number":3}}"""), h => headers.GetValueOrDefault(h));

        events.Should().ContainSingle();
        events[0].Key.Should().Be("github:d-1");
        events[0].Name.Should().Be("issues");
        events[0].Input["action"]!.GetValue<string>().Should().Be("opened");
        events[0].Input["payload"]!["issue"]!["number"]!.GetValue<int>().Should().Be(3);
    }

    [Theory]
    [InlineData(new string[0], "anything", true)]
    [InlineData(new[] { "invoice.paid" }, "invoice.paid", true)]
    [InlineData(new[] { "invoice.paid" }, "invoice.created", false)]
    [InlineData(new[] { "invoice.*" }, "invoice.created", true)]
    [InlineData(new[] { "invoice.*" }, "invoices.created", false)]
    [InlineData(new[] { "*" }, "push", true)]
    [InlineData(new[] { "push" }, null, false)]
    public void Wants_ShouldFilterByName(string[] filter, string name, bool wanted)
        => new WebhookPresetConfig { Preset = WebhookPresets.Stripe, Events = [.. filter] }.Wants(name).Should().Be(wanted);

    [Fact]
    public void Parse_ShouldCheckThePreset()
    {
        WebhookPresetConfig.Parse(null, out var none).Should().BeNull();
        none.Should().BeEmpty();

        WebhookPresetConfig.Parse(new JsonObject(), out none).Should().BeNull();
        none.Should().BeEmpty();

        WebhookPresetConfig.Parse(JsonNode.Parse("""{"preset":"slack"}"""), out var unknown).Should().BeNull();
        unknown.Should().ContainSingle().Which.Should().StartWith("preset:");

        WebhookPresetConfig.Parse(JsonNode.Parse("""{"preset":"meta"}"""), out var noToken).Should().BeNull();
        noToken.Should().ContainSingle().Which.Should().StartWith("verifyTokenSecret:");

        var meta = WebhookPresetConfig.Parse(JsonNode.Parse("""{"preset":"Meta","verifyTokenSecret":" Verify ","events":["messages"," ","messages"]}"""), out var errors);

        errors.Should().BeEmpty();
        meta!.Preset.Should().Be("meta");
        meta.VerifyTokenSecret.Should().Be("verify");
        meta.Events.Should().Equal("messages");

        // A token only Meta uses is dropped for the others.
        WebhookPresetConfig.Parse(JsonNode.Parse("""{"preset":"github","verifyTokenSecret":"v"}"""), out _)!.VerifyTokenSecret.Should().BeNull();

        WebhookPresetConfig.Read(meta.ToJson())!.Events.Should().Equal("messages");
        WebhookPresetConfig.Read(null).Should().BeNull();
    }
}
