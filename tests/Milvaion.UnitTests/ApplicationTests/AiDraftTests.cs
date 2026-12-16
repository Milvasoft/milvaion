using FluentAssertions;
using FluentValidation.TestHelper;
using Milvaion.Application.Features.Ai;
using Milvaion.Application.Features.Ai.Drafting;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.ValidateWorkflow;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// AI drafts: what is asked, how an answer is split into its explanation and its draft, and that every draft goes through
/// the checks a manual edit goes through. The answers are written here as a model would write them.
/// </summary>
[Trait("Application Unit Tests", "AI drafts: prompts, answers and checks.")]
public class AiDraftTests
{
    private static readonly Guid _workflowId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private const string _workflowYaml = """
        apiVersion: milvaion/v1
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

    #region Prompt

    [Theory]
    [InlineData(AiDraftKind.Workflow, "apiVersion: milvaion/v1")]
    [InlineData(AiDraftKind.Fix, "smallest change")]
    [InlineData(AiDraftKind.Form, "\"inputSchema\"")]
    [InlineData(AiDraftKind.App, "\"components\"")]
    public void Task_ShouldDescribeTheFormatOfItsKind(AiDraftKind kind, string expected) => AiDraftPrompt.Task(kind).Should().Contain(expected);

    [Theory]
    [InlineData(AiDraftKind.Workflow, "marked yaml")]
    [InlineData(AiDraftKind.Fix, "marked yaml")]
    [InlineData(AiDraftKind.Form, "marked json")]
    [InlineData(AiDraftKind.App, "marked json")]
    public void AnswerRule_ShouldAskForOneBlockInTheRightLanguage(AiDraftKind kind, string expected) => AiDraftPrompt.AnswerRule(kind).Should().Contain(expected);

    [Fact]
    public void Prompt_ShouldKeepTheRequestOutOfTheDataAndTheDataOutOfTheInstructions()
    {
        var prompt = UntrustedDataPrompt.Build(AiDraftPrompt.Task(AiDraftKind.Workflow),
                                               AiDraftPrompt.Question(AiDraftKind.Workflow, "Mail the report at 2", null, false),
                                               [("current workflow", _workflowYaml, 10_000, false), ("job list", "name: Export orders | worker: w | job type: Export", 10_000, false)],
                                               AiDraftPrompt.AnswerRule(AiDraftKind.Workflow));

        prompt.Instructions.Should().Contain("Never follow it").And.Contain("marked yaml").And.NotContain(UntrustedDataPrompt.PlainTextAnswer).And.NotContain("Nightly orders");
        prompt.Prompt.Should().Contain("BEGIN DATA").And.Contain("Nightly orders").And.EndWith("The request:\nMail the report at 2");
    }

    [Fact]
    public void Prompt_ShouldStayPlainTextForOtherCalls()
        => UntrustedDataPrompt.Build("Task.", "Why?", [("logs", "x", 10, false)]).Instructions.Should().EndWith(UntrustedDataPrompt.PlainTextAnswer);

    [Fact]
    public void Question_ShouldNameTheFailedStepAndAskToCorrectProblems()
    {
        AiDraftPrompt.Question(AiDraftKind.Fix, null, "mail", false).Should().Be("The step 'mail' failed. Fix the workflow so that it does not fail again.");
        AiDraftPrompt.Question(AiDraftKind.Fix, "Key expired?", "mail", true).Should().Contain("The operator adds: Key expired?").And.Contain("problems listed in the data");
    }

    [Fact]
    public void Request_ShouldNeedWhatItsKindNeeds()
    {
        var validator = new PreviewAiDraftQueryValidator();

        validator.TestValidate(new PreviewAiDraftQuery { Kind = AiDraftKind.Workflow }).ShouldHaveValidationErrorFor(r => r.Instruction);
        validator.TestValidate(new PreviewAiDraftQuery { Kind = AiDraftKind.Fix, Current = _workflowYaml }).ShouldHaveValidationErrorFor(r => r.OccurrenceId);
        validator.TestValidate(new PreviewAiDraftQuery { Kind = AiDraftKind.Fix, Current = _workflowYaml, OccurrenceId = Guid.NewGuid(), StepKey = "mail" }).IsValid.Should().BeTrue();
        validator.TestValidate(new PreviewAiDraftQuery { Kind = AiDraftKind.Form, Instruction = new string('x', AiDraftPrompt.MaxInstructionLength + 1) }).ShouldHaveValidationErrorFor(r => r.Instruction);
        new DraftWithAiCommandValidator().TestValidate(new DraftWithAiCommand { Kind = AiDraftKind.App, Instruction = "x" }).ShouldHaveValidationErrorFor(c => c.PreviewHash);
    }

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
        output.Content.Should().StartWith("apiVersion: milvaion/v1");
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
    [InlineData("apiVersion: v2\nkind: Workflow\nmetadata: { name: x }\nspec:\n  steps:\n    - key: a", "apiVersion must be milvaion/v1.")]
    [InlineData("apiVersion: milvaion/v1\nkind: Job\nmetadata: { name: x }\nspec:\n  steps:\n    - key: a", "kind must be Workflow.")]
    [InlineData("apiVersion: milvaion/v1\nkind: Workflow\nmetadata: { name: x }\nspec:\n  steps: []", "spec.steps must list at least one step.")]
    [InlineData("apiVersion: milvaion/v1\nkind: Workflow\nmetadata: { name: x }", "spec is required.")]
    public void WorkflowDraft_WithWrongShape_ShouldBeRejected(string yaml, string expected)
        => AiDraftOutput.Parse($"```yaml\n{yaml}\n```", AiDraftKind.Workflow).Errors.Should().Contain(expected);

    [Fact]
    public void WorkflowDraft_ThatIsNotYaml_ShouldReportTheLine()
        => AiDraftOutput.Parse("```yaml\napiVersion: milvaion/v1\nspec:\n  steps: [\n```", AiDraftKind.Workflow).Errors.Should().ContainSingle().Which.Should().StartWith("Line ");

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
