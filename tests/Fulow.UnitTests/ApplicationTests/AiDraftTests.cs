using FluentAssertions;
using Fulow.Application.Features.Ai;
using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Features.Ai.Drafting;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Features.Workflows.ValidateWorkflow;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ApplicationTests;

/// <summary>
/// AI drafts: what is asked, how an answer is split into its explanation and its draft, and that every draft goes through
/// the checks a manual edit goes through. The answers are written here as a model would write them.
/// </summary>
[Trait("Application Unit Tests", "AI drafts: prompts, answers and checks.")]
public class AiDraftTests
{
    private static readonly Guid _workflowId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const string _workflowYaml = """
        apiVersion: fulow/v1
        kind: Workflow
        metadata:
          name: Nightly orders
        spec:
          schedule:
            cron: "0 0 2 * * *"
          steps:
            - key: export
              job: Export orders
            - key: mail
              job: Send report
          edges:
            - from: export
              to: mail
        """;

    #region Editor attached to the assistant

    [Theory]
    [InlineData("workflow", "apiVersion: fulow/v1")]
    [InlineData("fix", "apiVersion: fulow/v1")]
    [InlineData("form", "\"inputSchema\"")]
    [InlineData("app", "\"components\"")]
    public void EditorBlock_ShouldGiveTheFormatOfItsKind(string kind, string expected)
        => AssistantEditor.Block(new AssistantEditorRequest { Kind = kind, Content = "" }).Should().Contain(expected).And.Contain("propose_draft").And.Contain("The editor is empty");

    [Fact]
    public void EditorBlock_ShouldCarryWhatTheEditorHolds_AndTheFailedStepOfAFix()
    {
        var occurrenceId = Guid.NewGuid();
        var block = AssistantEditor.Block(new AssistantEditorRequest { Kind = "fix", Content = _workflowYaml, OccurrenceId = occurrenceId, StepKey = "mail" });

        block.Should().StartWith("<editor kind=\"fix\">").And.Contain("Nightly orders").And.Contain($"occurrence id {occurrenceId}").And.Contain("'mail'").And.Contain("kind \"workflow\"");
    }

    [Fact]
    public void EditorBlock_ShouldBeNull_ForAnEditorThatIsNotKnown()
        => AssistantEditor.Block(new AssistantEditorRequest { Kind = "terminal", Content = "x" }).Should().BeNull();

    [Fact]
    public void ProposedDraft_ShouldNeedAnAttachedEditorOfItsKind()
    {
        var arguments = new JsonObject { ["kind"] = "workflow", ["content"] = _workflowYaml, ["explanation"] = "Mails the report." }.ToJsonString();

        AssistantEditor.Read(arguments, null).Error.Should().Contain("No editor is attached");
        AssistantEditor.Read(arguments, "form").Error.Should().Contain("kind \"form\"");

        var (kind, draft, error) = AssistantEditor.Read(arguments, "fix");

        error.Should().BeNull();
        kind.Should().Be("fix");
        draft.Explanation.Should().Be("Mails the report.");
        draft.Content.Should().Contain("Nightly orders");
    }

    [Fact]
    public void ProposedDraft_WithProblems_ShouldBeSentBackToTheModel()
    {
        var arguments = new JsonObject { ["kind"] = "workflow", ["content"] = "apiVersion: fulow/v1\nkind: Workflow\nspec: [", ["explanation"] = "x" }.ToJsonString();

        AssistantEditor.Read(arguments, "workflow").Error.Should().Contain("has problems").And.Contain("Line");
    }

    [Fact]
    public void Prompt_ShouldStayPlainTextForOtherCalls()
        => UntrustedDataPrompt.Build("Task.", "Why?", [("logs", "x", 10, false)]).Instructions.Should().EndWith(UntrustedDataPrompt.PlainTextAnswer);

    #endregion

    #region Workflow answers

    [Fact]
    public void Answer_ShouldBeSplitIntoExplanationAndYaml()
    {
        var output = AiDraftOutput.Parse($"Runs the export at 2 and mails the report.\n\n```yaml\n{_workflowYaml}\n```\n", AiDraftKind.Workflow);

        output.Errors.Should().BeEmpty();
        output.Explanation.Should().Be("Runs the export at 2 and mails the report.");
        output.Content.Should().Be(_workflowYaml);
    }

    [Fact]
    public void Answer_ShouldPreferTheYamlBlockOverOthers()
    {
        var output = AiDraftOutput.Parse($"Like this:\n```json\n{{\"a\":1}}\n```\nThe workflow:\n```yml\n{_workflowYaml}\n```", AiDraftKind.Fix);

        output.Errors.Should().BeEmpty();
        output.Content.Should().StartWith("apiVersion: fulow/v1");
    }

    [Fact]
    public void Answer_WithoutFence_ShouldBeReadFromItsFirstKey()
    {
        var output = AiDraftOutput.Parse($"Here it is.\n{_workflowYaml}", AiDraftKind.Workflow);

        output.Errors.Should().BeEmpty();
        output.Explanation.Should().Be("Here it is.");
        output.Content.Should().StartWith("apiVersion:");
    }

    [Fact]
    public void Answer_WithoutDraft_ShouldSaySo()
    {
        var output = AiDraftOutput.Parse("I cannot help with that.", AiDraftKind.Workflow);

        output.Content.Should().BeNull();
        output.Errors.Should().ContainSingle().Which.Should().Contain("no draft");
    }

    [Theory]
    [InlineData("apiVersion: v2\nkind: Workflow\nmetadata: { name: x }\nspec:\n  steps:\n    - key: a", "apiVersion must be fulow/v1.")]
    [InlineData("apiVersion: fulow/v1\nkind: Job\nmetadata: { name: x }\nspec:\n  steps:\n    - key: a", "kind must be Workflow.")]
    [InlineData("apiVersion: fulow/v1\nkind: Workflow\nmetadata: { name: x }\nspec:\n  steps: []", "spec.steps must list at least one step.")]
    [InlineData("apiVersion: fulow/v1\nkind: Workflow\nmetadata: { name: x }", "spec is required.")]
    public void WorkflowDraft_WithWrongShape_ShouldBeRejected(string yaml, string expected)
        => AiDraftOutput.Parse($"```yaml\n{yaml}\n```", AiDraftKind.Workflow).Errors.Should().Contain(expected);

    [Fact]
    public void WorkflowDraft_ThatIsNotYaml_ShouldReportTheLine()
        => AiDraftOutput.Parse("```yaml\napiVersion: fulow/v1\nspec:\n  steps: [\n```", AiDraftKind.Workflow).Errors.Should().ContainSingle().Which.Should().StartWith("Line ");

    [Fact]
    public void Definition_ShouldBeCheckedWithTheRulesOfASave()
    {
        var job = Guid.NewGuid();
        var valid = new CreateWorkflowCommand
        {
            Name = "draft",
            Steps =
            [
                new CreateWorkflowStepDto { TempId = "a", Key = "export", StepName = "Export", JobId = job, Order = 1 },
                new CreateWorkflowStepDto { TempId = "b", Key = "mail", StepName = "Mail", JobId = job, Order = 2 }
            ],
            Edges = [new CreateWorkflowEdgeDto { SourceTempId = "a", TargetTempId = "b" }]
        };

        ValidateWorkflowDefinitionQueryHandler.Check(valid).Should().BeEmpty();

        // What a model might get wrong: a cycle, a task without a job, a cron with five parts.
        valid.Edges.Add(new CreateWorkflowEdgeDto { SourceTempId = "b", TargetTempId = "a" });
        valid.Steps.Add(new CreateWorkflowStepDto { TempId = "c", Key = "orphan", StepName = "Orphan", NodeType = WorkflowNodeType.Task, Order = 3 });
        valid.CronExpression = "0 2 * * *";

        var errors = ValidateWorkflowDefinitionQueryHandler.Check(valid);

        errors.Should().Contain("Task nodes must have a Job.");
        errors.Should().Contain(e => e.Contains("cron", StringComparison.OrdinalIgnoreCase));
        errors.Should().Contain(e => e.Contains("circular", StringComparison.OrdinalIgnoreCase));
        ValidateWorkflowDefinitionQueryHandler.Check(null).Should().ContainSingle();
    }

    #endregion

    #region Form answers

    private const string _form = """
        {
          "inputSchema": {
            "type": "object",
            "required": ["name", "email"],
            "properties": {
              "name": { "type": "string", "title": "Name" },
              "email": { "type": "string", "format": "email", "title": "E-mail" },
              "kind": { "type": "string", "enum": ["person", "company"] },
              "company": { "type": "string" },
              "contract": { "type": "string", "title": "Contract" }
            }
          },
          "layout": {
            "steps": [
              { "title": " You ", "sections": [ { "columns": 2, "fields": [ { "name": "name" }, { "name": "email" } ] } ] },
              { "title": "Company", "sections": [ { "fields": [
                { "name": "kind" },
                { "name": "company", "showWhen": { "field": "kind", "op": "Equals", "value": "company" } },
                { "name": "contract", "control": "FILE", "accept": ".pdf", "maxSizeMb": 5 }
              ] } ] }
            ]
          }
        }
        """;

    [Fact]
    public void FormDraft_ShouldPassTheChecksOfATriggerAndBeCleaned()
    {
        var output = AiDraftOutput.Parse($"A sign-up form in two steps.\n```json\n{_form}\n```", AiDraftKind.Form);

        output.Errors.Should().BeEmpty();

        var form = JsonNode.Parse(output.Content)!;
        var firstStep = form["layout"]!["steps"]![0]!;
        var contract = form["layout"]!["steps"]![1]!["sections"]![0]!["fields"]![2]!;

        firstStep["title"]!.GetValue<string>().Should().Be("You");
        contract["control"]!.GetValue<string>().Should().Be("file");
        contract.AsObject().ContainsKey("isFile").Should().BeFalse("what is worked out from a field is not kept");
        form["layout"]!["steps"]![1]!["sections"]![0]!["fields"]![1]!["showWhen"]!["op"]!.GetValue<string>().Should().Be("equals");
        form["inputSchema"]!["required"]!.AsArray().Should().HaveCount(2);
    }

    [Fact]
    public void FormDraft_WithAFieldOutsideTheSchema_ShouldBeRejected()
    {
        var json = _form.Replace("{ \"name\": \"kind\" },", "{ \"name\": \"kind\" }, { \"name\": \"phone\" },");

        AiDraftOutput.Parse($"```json\n{json}\n```", AiDraftKind.Form).Errors.Should().Contain("layout: The field 'phone' is not a property of the input schema.");
    }

    [Fact]
    public void FormDraft_WithABadLayout_ShouldGetTheTriggersOwnErrors()
    {
        var json = _form.Replace("\"columns\": 2", "\"columns\": 9").Replace("\"maxSizeMb\": 5", "\"maxSizeMb\": 500");
        var errors = AiDraftOutput.Parse($"```json\n{json}\n```", AiDraftKind.Form).Errors;

        errors.Should().Contain(e => e.Contains("1 to 4 columns"));
        errors.Should().Contain(e => e.Contains("1 to 100 MB"));
    }

    [Fact]
    public void FormDraft_WithoutSchema_ShouldBeRejected()
        => AiDraftOutput.Parse("```json\n{ \"layout\": { \"steps\": [] } }\n```", AiDraftKind.Form).Errors.Should().Contain("inputSchema must be a JSON Schema object.");

    [Fact]
    public void FormDraft_ThatIsNotJson_ShouldBeRejected()
        => AiDraftOutput.Parse("```json\n{ \"inputSchema\": \n```", AiDraftKind.Form).Errors.Should().ContainSingle().Which.Should().StartWith("The draft is not valid JSON");

    #endregion

    #region App answers

    [Fact]
    public void AppDraft_ShouldPassTheChecksOfASave()
    {
        var page = $$"""
            Here is a support page.
            ```json
            { "components": [
              { "id": "head", "type": "text", "text": "Support", "variant": "heading" },
              { "id": "open", "type": "form", "workflowId": "{{_workflowId}}", "label": "Open", "waitForResult": true, "width": 6 },
              { "id": "result", "type": "table", "source": { "kind": "component", "componentId": "open" }, "columns": ["id", "state"], "width": 6 },
              { "id": "recent", "type": "runs", "workflowId": "{{_workflowId}}", "limit": 10 }
            ] }
            ```
            """;

        var output = AiDraftOutput.Parse(page, AiDraftKind.App);

        output.Errors.Should().BeEmpty();
        output.Explanation.Should().Be("Here is a support page.");
        JsonNode.Parse(output.Content)!["components"]!.AsArray().Should().HaveCount(4);
    }

    [Fact]
    public void AppDraft_WithBadComponents_ShouldGetTheAppsOwnErrors()
    {
        var page = """
            ```json
            { "components": [
              { "id": "1bad", "type": "text", "text": "x" },
              { "id": "chart", "type": "chart", "source": { "kind": "kv", "key": "stats" }, "chartType": "radar", "xField": "day" },
              { "id": "chart", "type": "video" }
            ] }
            ```
            """;

        var errors = AiDraftOutput.Parse(page, AiDraftKind.App).Errors;

        errors.Should().Contain(e => e.StartsWith("1bad: The id is"));
        errors.Should().Contain("chart: The chart is bar, line or pie.");
        errors.Should().Contain("chart: Two components have this id.");
        errors.Should().Contain(e => e.StartsWith("chart: The type is one of"));
    }

    #endregion
}
