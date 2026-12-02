using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// What upgraded conditions evaluate to is covered by WorkflowEngineRulesTests.
/// </summary>
public class WorkflowUpgraderTests
{
    private readonly Guid _a = Guid.CreateVersion7();
    private readonly Guid _b = Guid.CreateVersion7();
    private readonly Guid _c = Guid.CreateVersion7();

    [Fact]
    public void StoredDefinition_ShouldBeUpgradedOnRead()
    {
        var json = $$"""
            {"Steps":[
              {"Id":"{{_a}}","NodeType":0,"StepName":"Veri \u0131ndir","NodeConfigJson":null,"DataMappings":null,"DelaySeconds":5,"JobDataOverride":"{}"},
              {"Id":"{{_b}}","NodeType":1,"StepName":"Check","NodeConfigJson":"{\"expression\":\"@status == 'Completed'\"}"},
              {"Id":"{{_c}}","NodeType":0,"StepName":"Check","DataMappings":"{\"{{_a}}:total\":\"amount\"}"}],
             "Edges":[{"SourceStepId":"{{_a}}","TargetStepId":"{{_b}}","SourcePort":" "},{"SourceStepId":"{{_b}}","TargetStepId":"{{_c}}","SourcePort":" True "}]}
            """;

        var definition = JsonSerializer.Deserialize<WorkflowDefinition>(json, WorkflowJson.StorageOptions);

        definition.SchemaVersion.Should().Be(WorkflowDefinition.CurrentSchemaVersion);
        definition.Steps.Select(s => s.Key).Should().Equal("veri_indir", "check", "check_2");
        definition.Steps[0].Input.Should().BeNull();
        definition.Steps[0].DelaySeconds.Should().Be(5);
        definition.Steps[1].Config["expression"].GetValue<string>().Should().Be("{{ (steps.veri_indir.status == 'Completed') }}");
        definition.Steps[2].Input["amount"].GetValue<string>().Should().Be("{{ steps.veri_indir.result['total'] }}");
        definition.Edges.Select(e => e.SourcePort).Should().Equal(new[] { null, "true" });
        definition.Steps.Should().OnlyContain(s => s.NodeConfigJson == null && s.DataMappings == null && s.JobDataOverride == null);
    }

    [Fact]
    public void CurrentDefinition_ShouldStayAsItIs()
    {
        var step = new WorkflowStepDefinition { Id = _a, StepName = "A", Key = "mine", Input = new JsonObject { ["x"] = "{{ input.y }}" } };
        var json = JsonSerializer.Serialize(new WorkflowDefinition { SchemaVersion = WorkflowDefinition.CurrentSchemaVersion, Steps = [step] }, WorkflowJson.StorageOptions);

        JsonSerializer.Serialize(JsonSerializer.Deserialize<WorkflowDefinition>(json, WorkflowJson.StorageOptions), WorkflowJson.StorageOptions).Should().Be(json);
    }

    [Fact]
    public void Upgrade_ShouldGiveTheSameResultEveryTime()
    {
        var first = JsonSerializer.Serialize(Upgrade("{\"x\":1}", $$"""{"{{_a}}:y":"z"}"""));
        var second = JsonSerializer.Serialize(Upgrade("{\"x\":1}", $$"""{"{{_a}}:y":"z"}"""));

        second.Should().Be(first);
    }

    [Theory]
    [InlineData("{\"a\":{\"b\":1}}", null, "{\"a\":{\"b\":1}}")]
    [InlineData(null, "{\"A:item.name\":\"order.title\"}", "{\"order\":{\"title\":\"{{ steps.a.result['item']['name'] }}\"}}")]
    [InlineData("{\"keep\":1,\"v\":2}", "{\"A:*\":\"v\"}", "{\"keep\":1,\"v\":\"{{ steps.a.result }}\"}")]
    [InlineData(null, "{\"x\":\"v\"}", "{\"v\":\"{{ steps.a.result['x'] ?? steps.b.result['x'] }}\"}")]
    [InlineData(null, "{\"A:x\":\"v\",\"B:x\":\"v\"}", "{\"v\":\"{{ steps.b.result['x'] ?? steps.a.result['x'] }}\"}")]
    [InlineData(null, "{\"A:it's\":\"v\"}", "{\"v\":\"{{ steps.a.result['it\\\\'s'] }}\"}")]
    [InlineData("{\"t\":\"Hi {{name}}, {{secret:db}} {{{x}}}\"}", null, "{\"t\":\"Hi {{ '{{' }}name}}, {{secret:db}} {{ '{{' }}{x}}}\"}")]
    [InlineData("{}", "", null)]
    public void Input_ShouldHoldTheOverrideAndTheMappings(string jobDataOverride, string mappings, string expected)
    {
        var input = Upgrade(jobDataOverride, mappings?.Replace("A:", $"{_a}:").Replace("B:", $"{_b}:")).Input;

        Assert.True(JsonNode.DeepEquals(input, expected == null ? null : JsonNode.Parse(expected)), input?.ToJsonString());
    }

    [Fact]
    public void LiteralBracesOfAnOverride_ShouldEvaluateToThemselves()
    {
        var input = Upgrade("{\"t\":\"Hi {{name}} {{{x}}} {{secret:db}}\"}", null).Input;

        WorkflowTemplates.ApplyInput(null, input, new WorkflowExpressionContext(Guid.Empty, null, _ => null), DateTimeOffset.UtcNow)
                         .Should().Contain("Hi {{name}} {{{x}}} {{secret:db}}");
    }

    [Theory]
    [InlineData("{not json", null)]
    [InlineData("[1]", null)]
    [InlineData(null, "{not json")]
    [InlineData(null, "{\"missing:x\":\"v\"}")]
    [InlineData(null, "{\"A:\":\"v\"}")]
    public void Input_ThatCannotBeConverted_ShouldFailTheStep(string jobDataOverride, string mappings)
    {
        var input = Upgrade(jobDataOverride, mappings).Input;
        var act = () => WorkflowTemplates.ApplyInput("{}", input, new WorkflowExpressionContext(Guid.Empty, null, _ => null), DateTimeOffset.UtcNow);

        act.Should().Throw<FormatException>();
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("{\"expression\":\"nonsense\"}")]
    [InlineData("{\"expression\":5}")]
    [InlineData(null)]
    public void Condition_ThatCannotBeConverted_ShouldStayInvalid(string nodeConfig)
    {
        var definition = new WorkflowDefinition { Steps = [new() { Id = _a, NodeType = WorkflowNodeType.Condition, StepName = "Gate", NodeConfigJson = nodeConfig }] };

        WorkflowUpgrader.Upgrade(definition);

        var act = () => WorkflowDefinitionRules.ReadCondition(definition.Steps[0].Config?["expression"], "Config.expression");

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Snapshot_ShouldBeUpgradedWithItsJobNames()
    {
        var json = JsonSerializer.Serialize(new WorkflowSnapshot
        {
            Version = 3,
            Steps = [new() { Id = _a, StepName = "A", JobName = "Job A", JobVersion = 4, JobDataOverride = "{\"x\":1}" }],
            Edges = [new() { SourceStepId = _a, TargetStepId = _b }],
        });

        var snapshot = JsonSerializer.Deserialize<WorkflowSnapshot>(json, WorkflowJson.StorageOptions);

        snapshot.SchemaVersion.Should().Be(WorkflowDefinition.CurrentSchemaVersion);
        snapshot.Steps[0].Key.Should().Be("a");
        snapshot.Steps[0].JobName.Should().Be("Job A");
        snapshot.Steps[0].JobVersion.Should().Be(4);
        snapshot.Steps[0].Input["x"].GetValue<int>().Should().Be(1);
        snapshot.Edges.Should().ContainSingle(e => e.SourceStepId == _a);
    }

    [Theory]
    [InlineData("Load Data", "load_data")]
    [InlineData("  Çağrı -- Gönder!  ", "cagri_gonder")]
    [InlineData("IŞIK", "isik")]
    [InlineData("2. step", "step_2_step")]
    [InlineData("", "step")]
    [InlineData(null, "step")]
    [InlineData("数据", "step")]
    public void Key_ShouldBeASlugOfTheName(string name, string expected) => WorkflowStepKey.Create(name, []).Should().Be(expected);

    [Fact]
    public void Key_ShouldBeUniqueAndValid()
    {
        var taken = new HashSet<string>();
        var name = new string('x', 80);

        for (var i = 0; i < 12; i++)
            WorkflowStepKey.IsValid(WorkflowStepKey.Create(name, taken)).Should().BeTrue();

        taken.Should().HaveCount(12);
    }

    // a and b -> c, which has the override and the mappings
    private WorkflowStepDefinition Upgrade(string jobDataOverride, string mappings)
    {
        var definition = new WorkflowDefinition
        {
            Steps =
            [
                new() { Id = _a, StepName = "A" },
                new() { Id = _b, StepName = "B" },
                new() { Id = _c, StepName = "C", JobDataOverride = jobDataOverride, DataMappings = mappings },
            ],
            Edges = [new() { SourceStepId = _a, TargetStepId = _c, Order = 1 }, new() { SourceStepId = _b, TargetStepId = _c, Order = 2 }],
        };

        WorkflowUpgrader.Upgrade(definition);

        return definition.Steps[2];
    }
}
