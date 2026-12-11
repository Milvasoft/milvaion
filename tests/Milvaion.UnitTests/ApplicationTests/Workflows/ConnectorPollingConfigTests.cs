using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Polling triggers that watch a connector action for new items.
/// </summary>
public class ConnectorPollingConfigTests
{
    private static (PollingTriggerConfig Config, List<string> Errors) Parse(string json)
    {
        var config = (PollingTriggerConfig)EventTriggerConfig.Parse(WorkflowTriggerKind.Polling, JsonNode.Parse(json), out var errors);

        return (config, errors);
    }

    [Fact]
    public void Trigger_OfTheConnector_ShouldBeEnough()
    {
        var (config, errors) = Parse("""{"source":"connector","connector":{"connection":"mail","trigger":"newMessages","input":{"query":"is:unread"}}}""");

        errors.Should().BeEmpty();
        config.Connector.Trigger.Should().Be("newMessages");
        config.Http.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"source":"connector"}""", "connector:")]
    [InlineData("""{"source":"connector","connector":{"trigger":"t"}}""", "connector.connection:")]
    [InlineData("""{"source":"connector","connector":{"connection":"c"}}""", "connector.action:")]
    [InlineData("""{"source":"connector","connector":{"connection":"c","action":"list"}}""", "connector.idPath:")]
    [InlineData("""{"source":"connector","connector":{"connection":"c","action":"list","idPath":"a[0]"}}""", "connector.idPath:")]
    [InlineData("""{"source":"connector","connector":{"connection":"c","trigger":"t","timeoutSeconds":0}}""", "connector.timeoutSeconds:")]
    [InlineData("""{"source":"connector","dedupeKey":"{{ input.x }}","connector":{"connection":"c","trigger":"t"}}""", "dedupeKey:")]
    public void Settings_ShouldBeChecked(string json, string error) => Parse(json).Errors.Should().Contain(e => e.StartsWith(error));

    [Fact]
    public void At_ShouldFollowDottedPaths()
    {
        var body = JsonNode.Parse("""{"data":[{"id":"a","from":{"id":7}}],"entry":{"id":"e"}}""");

        ConnectorProbeConfig.At(body, "data")!.AsArray().Should().HaveCount(1);
        ConnectorProbeConfig.At(body, "$.entry.id")!.GetValue<string>().Should().Be("e");
        ConnectorProbeConfig.At(body, "data.0.from.id")!.GetValue<int>().Should().Be(7);
        ConnectorProbeConfig.At(body, "missing.path").Should().BeNull();
        ConnectorProbeConfig.At(body, null).Should().BeSameAs(body);
    }

    [Fact]
    public void Items_ShouldHaveTheirIds()
    {
        var body = JsonNode.Parse("""{"messages":[{"id":"m2"},{"id":5},{"name":"no id"},{"id":""}]}""");

        var items = ConnectorPollingSource.ItemsOf(body, "messages", "id", "mail", "listMessages");

        items.Select(i => i.Id).Should().Equal("m2", "5");
        items[0].Event["item"]!["id"]!.GetValue<string>().Should().Be("m2");
        items[0].Event["connection"]!.GetValue<string>().Should().Be("mail");
        items[0].Event["action"]!.GetValue<string>().Should().Be("listMessages");
    }

    [Fact]
    public void Items_ShouldBeEmptyWhenTheListIsLeftOut()
    {
        // Gmail leaves out "messages" when there are none.
        ConnectorPollingSource.ItemsOf(JsonNode.Parse("""{"resultSizeEstimate":0}"""), "messages", "id", "c", "a").Should().BeEmpty();

        var notAList = () => ConnectorPollingSource.ItemsOf(JsonNode.Parse("""{"messages":{"id":1}}"""), "messages", "id", "c", "a");
        notAList.Should().Throw<Milvaion.Infrastructure.Services.Triggers.EventTriggerException>();

        ConnectorPollingSource.ItemsOf(JsonNode.Parse("""[{"id":1}]"""), null, "id", "c", "a").Should().ContainSingle();
    }
}
