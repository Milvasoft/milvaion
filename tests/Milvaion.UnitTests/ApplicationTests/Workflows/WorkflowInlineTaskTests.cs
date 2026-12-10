using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Importing;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowInlineTaskTests
{
    private static JsonObject Json(string json) => JsonNode.Parse(json).AsObject();

    #region Configuration

    [Fact]
    public void Read_ShouldGiveWorkerJobTypeAndRouting()
    {
        var task = WorkflowInlineTasks.Read(Json("""{ "inline": { "workerId": "mail", "jobType": "Send", "routingPattern": "mail.*" } }"""));

        task.Should().Be(new WorkflowInlineTask("mail", "Send", "mail.*"));
    }

    [Fact]
    public void Read_WithoutInlinePart_ShouldGiveNull()
    {
        WorkflowInlineTasks.Read(null).Should().BeNull();
        WorkflowInlineTasks.Read(Json("""{ "other": 1 }""")).Should().BeNull();
    }

    [Theory]
    [InlineData("""{ "inline": { "jobType": "Send" } }""", "workerId")]
    [InlineData("""{ "inline": { "workerId": "mail" } }""", "jobType")]
    [InlineData("""{ "inline": { "workerId": "{{ input.w }}", "jobType": "Send" } }""", "workerId")]
    [InlineData("""{ "inline": { "workerId": 5, "jobType": "Send" } }""", "workerId")]
    public void Validate_ShouldRefuseIncompleteParts(string config, string field)
    {
        var act = () => WorkflowInlineTasks.Validate(Json(config));

        act.Should().Throw<FormatException>().WithMessage($"*Config.inline.{field}*");
    }

    [Fact]
    public void Validate_ShouldRefuseTooLongNames()
    {
        var act = () => WorkflowInlineTasks.Validate(new JsonObject { ["inline"] = new JsonObject { ["workerId"] = new string('w', 201), ["jobType"] = "Send" } });

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void WriteAndRemove_ShouldKeepTheRestOfTheConfiguration()
    {
        var config = WorkflowInlineTasks.Write(Json("""{ "x": 1 }"""), new WorkflowInlineTask("mail", "Send"));

        WorkflowInlineTasks.IsInline(config).Should().BeTrue();
        WorkflowInlineTasks.Remove(config).ToJsonString().Should().Be("""{"x":1}""");
        WorkflowInlineTasks.Remove(WorkflowInlineTasks.Write(null, new WorkflowInlineTask("a", "b"))).Should().BeNull();
    }

    [Fact]
    public void IsInline_ShouldOnlyHoldForTaskSteps()
    {
        var config = Json("""{ "inline": { "workerId": "w", "jobType": "j" } }""");

        WorkflowInlineTasks.IsInline(new WorkflowStepDefinition { NodeType = WorkflowNodeType.Task, Config = config }).Should().BeTrue();
        WorkflowInlineTasks.IsInline(new WorkflowStepDefinition { NodeType = WorkflowNodeType.Condition, Config = config }).Should().BeFalse();
    }

    #endregion

    #region Dispatch

    [Fact]
    public void ForDispatch_ShouldRunTheVersionsWorkerAndJobType()
    {
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            DisplayName = "W / old",
            WorkerId = "old-worker",
            JobNameInWorker = "OldJob",
            RoutingPattern = "old.*",
            JobData = """{"fixed":1}""",
            OwnerWorkflowId = Guid.CreateVersion7(),
        };

        var step = new WorkflowStepDefinition
        {
            Id = Guid.CreateVersion7(),
            NodeType = WorkflowNodeType.Task,
            StepName = "Send mail",
            Config = Json("""{ "inline": { "workerId": "mail", "jobType": "Send", "routingPattern": "mail.send" } }"""),
        };

        var dispatched = WorkflowInlineTasks.ForDispatch(job, step);

        dispatched.Should().NotBeSameAs(job);
        dispatched.Id.Should().Be(job.Id);
        dispatched.WorkerId.Should().Be("mail");
        dispatched.JobNameInWorker.Should().Be("Send");
        dispatched.RoutingPattern.Should().Be("mail.send");
        dispatched.JobData.Should().Be("{}");
        dispatched.DisplayName.Should().Be("Send mail");
        dispatched.OwnerWorkflowId.Should().Be(job.OwnerWorkflowId);
        job.WorkerId.Should().Be("old-worker");
    }

    [Fact]
    public void ForDispatch_OfAnExistingJobStep_ShouldGiveTheJobItself()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), WorkerId = "w", JobNameInWorker = "j", JobData = "{}" };

        WorkflowInlineTasks.ForDispatch(job, new WorkflowStepDefinition { NodeType = WorkflowNodeType.Task }).Should().BeSameAs(job);
        WorkflowInlineTasks.ForDispatch(job, null).Should().BeSameAs(job);
    }

    [Fact]
    public void FixedData_ShouldLeaveOutExpressions()
    {
        var data = WorkflowInlineTasks.FixedData(JsonNode.Parse("""{ "to": "{{ input.mail }}", "subject": "Hi", "options": { "html": true } }"""));

        JsonNode.DeepEquals(JsonNode.Parse(data), JsonNode.Parse("""{ "subject": "Hi", "options": { "html": true } }""")).Should().BeTrue(data);
        WorkflowInlineTasks.FixedData(null).Should().Be("{}");
    }

    [Fact]
    public void MergeUnder_ShouldLetTheStepInputWin()
    {
        var merged = WorkflowInlineTasks.MergeUnder("""{ "a": 1, "b": { "c": 2, "d": 3 } }""", JsonNode.Parse("""{ "b": { "c": 9 }, "e": "{{ input.x }}" }"""));

        merged.ToJsonString().Should().Be("""{"a":1,"b":{"c":9,"d":3},"e":"{{ input.x }}"}""");
    }

    #endregion

    #region Import

    private static ImportWorkflowSpec Spec(bool stepOnly = true, bool polled = false, int uses = 1)
    {
        var spec = new ImportWorkflowSpec
        {
            Name = "Nightly",
            Jobs = [new ImportJobSpec { Ref = "send", DisplayName = "Send", WorkerId = "mail", JobName = "SendMail", JobData = JsonNode.Parse("""{ "from": "ops@x", "to": "a@x" }"""), StepOnly = stepOnly }],
        };

        for (var i = 0; i < uses; i++)
            spec.Steps.Add(new ImportStepSpec { Key = $"send{i}", Name = "Send", NodeType = WorkflowNodeType.Task, JobRef = "send", Input = JsonNode.Parse("""{ "to": "{{ input.to }}" }""") });

        if (polled)
            spec.Triggers.Add(new ImportTriggerSpec { Name = "poll", JobRef = "send" });

        return spec;
    }

    [Fact]
    public void Import_ShouldMakeAStepOnlyJobAnInlineStep()
    {
        var jobId = Guid.CreateVersion7();
        var command = ImportWorkflows.ToCommand(Spec(), _ => jobId, _ => Guid.Empty);

        var step = command.Steps.Single();

        WorkflowInlineTasks.Read(step.Config).Should().Be(new WorkflowInlineTask("mail", "SendMail"));
        step.JobId.Should().Be(jobId);
        step.Input.ToJsonString().Should().Be("""{"from":"ops@x","to":"{{ input.to }}"}""");
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, true, 1)]
    [InlineData(true, false, 2)]
    public void Import_ShouldKeepOtherJobsAsJobs(bool stepOnly, bool polled, int uses)
    {
        var spec = Spec(stepOnly, polled, uses);

        ImportWorkflows.InlineJobs(spec).Should().BeEmpty();
        ImportWorkflows.ToCommand(spec, _ => Guid.CreateVersion7(), _ => Guid.Empty).Steps.Should().OnlyContain(s => !WorkflowInlineTasks.IsInline(s.Config));
    }

    [Fact]
    public void Import_InlineStep_ShouldPassTheCommandRules()
    {
        var command = ImportWorkflows.ToCommand(Spec(), _ => Guid.CreateVersion7(), _ => Guid.Empty);

        WorkflowDefinitionRules.Validate(command.Steps, command.Edges).Should().BeEmpty();
    }

    [Fact]
    public void CreateValidator_ShouldAcceptAnInlineStepWithoutAJob()
    {
        var command = new CreateWorkflowCommand
        {
            Name = "W",
            Steps = [new CreateWorkflowStepDto { TempId = "a", Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, Config = Json("""{ "inline": { "workerId": "w", "jobType": "j" } }""") }],
            Edges = [],
        };

        new CreateWorkflowCommandValidator().Validate(command).Errors.Should().NotContain(e => e.PropertyName.EndsWith("JobId"));
    }

    #endregion
}
