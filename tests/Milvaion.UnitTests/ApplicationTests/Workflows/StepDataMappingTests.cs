using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class StepDataMappingTests
{
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();

    [Fact]
    public void Apply_ShouldMapTheWholeResult()
        => ShouldBe(Apply("{\"keep\":1}", $$"""{"{{_a}}:*":"payload"}""", Done("{\"x\":{\"y\":2}}")), "{\"keep\":1,\"payload\":{\"x\":{\"y\":2}}}");

    [Fact]
    public void Apply_ShouldMapAPlainTextResultAsAString()
        => ShouldBe(Apply(null, $$"""{"{{_a}}:*":"text"}""", Done("plain text")), "{\"text\":\"plain text\"}");

    [Fact]
    public void Apply_ShouldMapNestedFieldsIgnoringCase()
        => ShouldBe(Apply(null, $$"""{"{{_a}}:item.name":"order.title"}""", Done("{\"Item\":{\"Name\":\"Widget\"}}")), "{\"order\":{\"title\":\"Widget\"}}");

    [Fact]
    public void Apply_ShouldMapAJsonNull()
        => ShouldBe(Apply("{\"v\":1}", $$"""{"{{_a}}:x":"v"}""", Done("{\"x\":null}")), "{\"v\":null}");

    [Fact]
    public void Apply_WithoutStepId_ShouldReadFromAParentOnly()
    {
        // a finished first but is not a parent of the step.
        var occurrences = new Dictionary<Guid, JobOccurrence> { [_a] = Done("{\"x\":\"other\"}"), [_b] = Done("{\"x\":\"parent\"}") };

        ShouldBe(StepDataMapping.Apply(null, "{\"x\":\"v\"}", [_b], occurrences), "{\"v\":\"parent\"}");
    }

    [Fact]
    public void Apply_WithoutStepId_ShouldReadFromTheFirstParentThatHasThePath()
    {
        var occurrences = new Dictionary<Guid, JobOccurrence> { [_a] = Done("{\"y\":1}"), [_b] = Done("{\"x\":2}") };

        ShouldBe(StepDataMapping.Apply(null, "{\"x\":\"v\"}", [_a, _b], occurrences), "{\"v\":2}");
    }

    [Theory]
    [InlineData("x")]
    [InlineData("ID:x")]
    public void Apply_ShouldLeaveOutASkippedSource(string source)
        => ShouldBe(Apply("{\"v\":1}", $$"""{"{{source.Replace("ID", _a.ToString())}}":"v"}""", new JobOccurrence { StepStatus = WorkflowStepStatus.Skipped }), "{\"v\":1}");

    [Theory]
    [InlineData("{\"ID:missing\":\"v\"}", "{\"x\":1}", null)]
    [InlineData("{\"ID:x.y\":\"v\"}", "{\"x\":1}", null)]
    [InlineData("{\"missing\":\"v\"}", "{\"x\":1}", null)]
    [InlineData("{\"ID:x\":\"v\"}", "plain text", null)]
    [InlineData("{\"ID:x\":\"v\"}", null, null)]
    [InlineData("{\"ID:x\":\"v\"}", "{\"x\":1}", "[1]")]
    [InlineData("{\"ID:x\":\"v\"}", "{\"x\":1}", "not json")]
    [InlineData("{\"ID:x\":\"v\"}", "{\"x\":1,\"x\":2}", null)]
    [InlineData("{\"ID:x\":\"v\"}", "{\"x\":1}", "{\"a\":1,\"a\":2}")]
    [InlineData("not json", "{\"x\":1}", null)]
    [InlineData("{\"step-1:x\":\"v\"}", "{\"x\":1}", null)]
    public void Apply_ShouldFailInsteadOfSkippingAMapping(string mappings, string result, string jobData)
    {
        var act = () => Apply(jobData, mappings.Replace("ID", _a.ToString()), Done(result));

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Apply_UnknownStep_ShouldFail()
    {
        var act = () => Apply(null, $$"""{"{{_b}}:x":"v"}""", Done("{\"x\":1}"));

        act.Should().Throw<FormatException>();
    }

    private static string Apply(string jobData, string mappings, JobOccurrence source)
        => StepDataMapping.Apply(jobData, mappings, [_a], new Dictionary<Guid, JobOccurrence> { [_a] = source });

    private static JobOccurrence Done(string result) => new() { StepStatus = WorkflowStepStatus.Completed, Result = result };

    private static void ShouldBe(string actual, string expected) => Assert.True(JsonNode.DeepEquals(JsonNode.Parse(actual), JsonNode.Parse(expected)), $"{actual} should equal {expected}");
}
