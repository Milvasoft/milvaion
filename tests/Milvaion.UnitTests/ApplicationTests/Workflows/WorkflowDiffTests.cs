using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowDiffTests
{
    private static readonly Guid _a = Guid.CreateVersion7();
    private static readonly Guid _b = Guid.CreateVersion7();
    private static readonly Guid _c = Guid.CreateVersion7();

    [Fact]
    public void Compare_ShouldListSettingsStepsAndEdgesThatChanged()
    {
        var workflow = new Workflow
        {
            Version = 2,
            TimeoutSeconds = 60,
            Definition = Definition([(_a, "a", "A", 1), (_b, "b", "B", 1)], (_a, _b)),
            DraftDefinition = Definition([(_a, "a", "A", 2), (_c, "c", "C", 1)], (_a, _c)),
            Versions = [new WorkflowSnapshot { Version = 1, TimeoutSeconds = 30, Steps = [], Edges = [] }],
        };

        var draft = WorkflowDiff.Compare(WorkflowVersioning.Find(workflow, null), WorkflowVersioning.Find(workflow, "draft"));

        draft.Settings.Should().BeEmpty();
        draft.Steps.Select(s => $"{s.Key} {s.Change}").Should().BeEquivalentTo("a changed", "b removed", "c added");
        draft.Steps.Single(s => s.Key == "a").Fields.Should().ContainSingle(f => f.Field == "input");
        draft.Edges.Select(e => $"{e.Change} {e.SourceKey}-{e.TargetKey}").Should().BeEquivalentTo("removed a-b", "added a-c");

        var versions = WorkflowDiff.Compare(WorkflowVersioning.Find(workflow, "1"), WorkflowVersioning.Find(workflow, "2"));

        versions.Settings.Should().ContainSingle(f => f.Field == "timeoutSeconds").Which.From.GetValue<int>().Should().Be(30);
        WorkflowVersioning.Find(workflow, "3").Should().BeNull();
    }

    [Fact]
    public void Validate_IncompleteDraft_ShouldListWhatIsMissing()
    {
        var jobId = Guid.CreateVersion7();
        var definition = Definition([(_a, "a", "A", 1), (_b, "a", "B", 1)], (_a, _b), (_b, _a));

        definition.Steps[0].JobId = jobId;

        WorkflowVersioning.Validate(definition, [jobId]).Should().Contain(e => e.Contains("circular")).And.Contain(e => e.Contains("'B', JobId"));
        WorkflowVersioning.Validate(definition, []).Should().Contain(e => e.Contains("'A', JobId"));
        WorkflowVersioning.Validate(new WorkflowDefinition(), []).Should().ContainSingle();

        var valid = Definition([(_a, "a", "A", 1)]);
        valid.Steps[0].JobId = jobId;

        WorkflowVersioning.Validate(valid, [jobId]).Should().BeEmpty();
    }

    private static WorkflowDefinition Definition((Guid Id, string Key, string Name, int X)[] steps, params (Guid From, Guid To)[] edges) => new()
    {
        SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
        Steps = [.. steps.Select(s => new WorkflowStepDefinition { Id = s.Id, Key = s.Key, StepName = s.Name, NodeType = WorkflowNodeType.Task, Input = new JsonObject { ["x"] = s.X } })],
        Edges = [.. edges.Select(e => new WorkflowEdgeDefinition { SourceStepId = e.From, TargetStepId = e.To })],
    };
}
