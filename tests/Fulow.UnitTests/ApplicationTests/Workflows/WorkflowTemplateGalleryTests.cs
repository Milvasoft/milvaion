using FluentAssertions;
using Fulow.Application.Connectors;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Workflows;
using Fulow.Domain.Enums;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Fulow.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Every template of the gallery is a workflow the API accepts, and says what it needs.
/// </summary>
[Trait("Workflow Unit Tests", "Templates of the gallery are valid.")]
public class WorkflowTemplateGalleryTests
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static TheoryData<string> Ids() => [.. WorkflowTemplateGallery.All.Select(t => t.Id)];

    [Fact]
    public void Gallery_HasTemplatesWithUniqueIds() => WorkflowTemplateGallery.All.Select(t => t.Id).Should().HaveCountGreaterThanOrEqualTo(15).And.OnlyHaveUniqueItems();

    [Theory]
    [MemberData(nameof(Ids))]
    public void Template_IsAValidPausedWorkflow(string id)
    {
        var template = WorkflowTemplateGallery.All.Single(t => t.Id == id);
        var command = template.Workflow.Deserialize<CreateWorkflowCommand>(_options);

        command.IsActive.Should().BeFalse("a template must not start running on its own");
        command.Description.Should().NotBeNullOrWhiteSpace();
        WorkflowDefinitionRules.Validate(command.Steps, command.Edges).Should().BeEmpty();

        foreach (var transform in command.Steps.Where(s => s.NodeType == Milvasoft.Fulow.Sdk.Domain.Enums.WorkflowNodeType.Transform))
            WorkflowTransform.Validate(transform.Config);

        if (template.Trigger != null)
            Enum.TryParse<WorkflowTriggerKind>(template.Trigger["kind"]!.GetValue<string>(), out _).Should().BeTrue();
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void Template_NamesEveryAppItUses_AndActionsThatExist(string id)
    {
        var template = WorkflowTemplateGallery.All.Single(t => t.Id == id);

        foreach (var input in template.Workflow["steps"]!.AsArray().Select(s => s!["input"]).OfType<JsonObject>().Where(i => i["connector"] != null))
        {
            var key = input["connector"]!["connection"]!.GetValue<string>();
            var action = BuiltInConnectors.Find(key)?.Actions.SingleOrDefault(a => a.Name == input["connector"]!["action"]!.GetValue<string>());

            template.Needs.Should().Contain(key);
            action.Should().NotBeNull($"{key} has no such action");
        }
    }
}
