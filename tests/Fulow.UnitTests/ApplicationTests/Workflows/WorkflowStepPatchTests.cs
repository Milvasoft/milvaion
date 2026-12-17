using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using FluentAssertions;
using Fulow.Application.Dtos.WorkflowDtos;
using Fulow.Application.Features.Workflows.UpdateWorkflow;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ApplicationTests.Workflows;

[Trait("Workflows", "Changing one step.")]
public class WorkflowStepPatchTests
{
    private static readonly Guid _readId = Guid.CreateVersion7();
    private static readonly Guid _saveId = Guid.CreateVersion7();
    private static readonly Guid _joinId = Guid.CreateVersion7();

    private static List<WorkflowStepDto> Stored() =>
    [
        new() { Id = _readId, Key = "read_file", StepName = "Read", NodeType = WorkflowNodeType.FileData, Order = 1, Config = new JsonObject { ["operation"] = "read" }, PositionX = 10, PositionY = 20 },
        new()
        {
            Id = _saveId, Key = "database", StepName = "Save", NodeType = WorkflowNodeType.Task, Order = 2, JobId = Guid.CreateVersion7(),
            Input = new JsonObject { ["ConnectionString"] = "{{secret:salesdemo-writer}}", ["Query"] = "INSERT ..." },
            DelaySeconds = 5,
        },
        new()
        {
            Id = _joinId, Key = "aggregate_with_comma", StepName = "Aggregate with comma", NodeType = WorkflowNodeType.Task, Order = 3,
            Config = new JsonObject { ["inline"] = new JsonObject { ["worker"] = "script" } },
            Input = new JsonObject { ["Language"] = "CSharp", ["Code"] = "", ["Files"] = new JsonArray("old.json") },
        },
    ];

    [Fact]
    public void Apply_ShouldChangeOnlyTheNamedStep_AndKeepTheSecretReferencesOfTheOthers()
    {
        var steps = WorkflowStepPatch.ToSteps(Stored());

        var problem = WorkflowStepPatch.Apply(steps, "aggregate_with_comma", new WorkflowStepChange
        {
            Input = new JsonObject { ["Code"] = "Console.WriteLine(1);" },
        });

        problem.Should().BeNull();

        var join = steps.Single(s => s.Key == "aggregate_with_comma");
        join.Input["Code"].GetValue<string>().Should().Be("Console.WriteLine(1);");
        join.Input["Language"].GetValue<string>().Should().Be("CSharp", "a merge patch keeps what it does not name");
        join.Config["inline"]["worker"].GetValue<string>().Should().Be("script");

        var save = steps.Single(s => s.Key == "database");
        save.Input["ConnectionString"].GetValue<string>().Should().Be("{{secret:salesdemo-writer}}");
        save.DelaySeconds.Should().Be(5);
        save.TempId.Should().Be(_saveId.ToString(), "an existing step keeps its id");
        steps.Single(s => s.Key == "read_file").PositionX.Should().Be(10);
    }

    [Fact]
    public void Apply_ShouldNotChangeTheStoredSteps()
    {
        var stored = Stored();
        var steps = WorkflowStepPatch.ToSteps(stored);

        WorkflowStepPatch.Apply(steps, "aggregate_with_comma", new WorkflowStepChange { Input = new JsonObject { ["Code"] = "x" } });

        stored.Single(s => s.Key == "aggregate_with_comma").Input["Code"].GetValue<string>().Should().BeEmpty();
    }

    [Fact]
    public void Apply_ShouldRemoveNullProperties_AndReplaceArrays()
    {
        var steps = WorkflowStepPatch.ToSteps(Stored());

        WorkflowStepPatch.Apply(steps, "aggregate_with_comma", new WorkflowStepChange
        {
            Input = JsonNode.Parse("""{ "Language": null, "Files": ["rows.json"] }"""),
        });

        var input = steps.Single(s => s.Key == "aggregate_with_comma").Input.AsObject();
        input.ContainsKey("Language").Should().BeFalse();
        input["Files"].AsArray().Select(f => f.GetValue<string>()).Should().Equal("rows.json");
    }

    [Fact]
    public void Apply_ShouldSetNameDelayAndDisabled()
    {
        var steps = WorkflowStepPatch.ToSteps(Stored());

        WorkflowStepPatch.Apply(steps, "read_file", new WorkflowStepChange { StepName = "Dosya oku", DelaySeconds = 3, Disabled = true }).Should().BeNull();

        var read = steps.Single(s => s.Key == "read_file");
        read.StepName.Should().Be("Dosya oku");
        read.DelaySeconds.Should().Be(3);
        read.Disabled.Should().BeTrue();
    }

    [Fact]
    public void Apply_ShouldNameTheKeys_WhenTheStepIsUnknown()
    {
        var problem = WorkflowStepPatch.Apply(WorkflowStepPatch.ToSteps(Stored()), "nope", new WorkflowStepChange { StepName = "x" });

        problem.Should().Contain("nope").And.Contain("read_file").And.Contain("aggregate_with_comma");
    }

    [Fact]
    public void Apply_ShouldRefuse_WhenNothingChanges_OrTheNameIsEmpty()
    {
        WorkflowStepPatch.Apply(WorkflowStepPatch.ToSteps(Stored()), "read_file", new WorkflowStepChange()).Should().NotBeNull();
        WorkflowStepPatch.Apply(WorkflowStepPatch.ToSteps(Stored()), "read_file", new WorkflowStepChange { StepName = " " }).Should().NotBeNull();
    }

    [Fact]
    public void ToEdges_ShouldKeepPortsAndConfig()
    {
        var edges = WorkflowStepPatch.ToEdges([new WorkflowEdgeDto { SourceStepId = _readId, TargetStepId = _saveId, SourcePort = "true", Label = "ok", Order = 1, EdgeConfigJson = "{}" }]);

        edges.Should().ContainSingle();
        edges[0].SourceTempId.Should().Be(_readId.ToString());
        edges[0].TargetTempId.Should().Be(_saveId.ToString());
        edges[0].SourcePort.Should().Be("true");
        edges[0].EdgeConfigJson.Should().Be("{}");
    }

    [Fact]
    public void Apply_ShouldReplaceTheRateLimits_AndRemoveThemWithAnEmptyList()
    {
        var steps = WorkflowStepPatch.ToSteps(Stored());

        WorkflowStepPatch.Apply(steps, "database", new WorkflowStepChange { RateLimits = [new() { Name = "erp-api", Units = 3 }] }).Should().BeNull();
        steps.Single(s => s.Key == "database").RateLimits.Should().ContainSingle().Which.Units.Should().Be(3);

        // The other steps go back as they were stored, with their limits.
        var stored = Stored();
        stored[1].RateLimits = [new() { Name = "erp-api" }];
        var again = WorkflowStepPatch.ToSteps(stored);
        again.Single(s => s.Key == "database").RateLimits.Should().ContainSingle();

        WorkflowStepPatch.Apply(again, "database", new WorkflowStepChange { RateLimits = [] }).Should().BeNull();
        again.Single(s => s.Key == "database").RateLimits.Should().BeNull();
    }
}
