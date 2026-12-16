using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.TestWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Steps held inside a ForEach (its loop body) or a TryCatch, the TryCatch node itself, and pinned outputs of test runs.
/// </summary>
[Trait("Category", "Unit")]
public class WorkflowInlineBodyTests
{
    private static readonly DateTime _start = new(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc);
    private static readonly Guid _fetch = Guid.CreateVersion7();
    private static readonly Guid _save = Guid.CreateVersion7();

    #region Reading and validating a body

    [Fact]
    public void Read_ShouldGiveTheStepsAndEdgesOfTheBody()
    {
        var definition = WorkflowInlineBody.Read(Body());

        definition.Steps.Select(s => s.Key).Should().Equal("fetch", "save");
        definition.Steps[0].NodeType.Should().Be(WorkflowNodeType.Task);
        definition.Steps[0].Input!.ToJsonString().Should().Be("""{"id":"{{ input.id }}"}""");
        definition.Steps[1].Policy!.MaxAttempts.Should().Be(3);
        definition.Edges.Should().ContainSingle().Which.Should().Match<WorkflowEdgeDefinition>(e => e.SourceStepId == _fetch && e.TargetStepId == _save);
    }

    [Theory]
    [InlineData("""{"body": 5}""", "Config.body: It must be an object")]
    [InlineData("""{"body": {"steps": []}}""", "Config.body.steps: The body needs at least one step.")]
    [InlineData("""{"body": {"steps": [{"key": "a", "jobId": "01a1d6f5-59e0-7465-9423-a145e95a45a1"}]}}""", "Config.body.steps[0].id: *")]
    [InlineData("""{"body": {"steps": [{"id": "01a1d6f5-59e0-7465-9423-a145e95a45a1"}]}}""", "Config.body.steps[0].key: *")]
    [InlineData("""{"body": {"steps": [{"id": "01a1d6f5-59e0-7465-9423-a145e95a45a1", "key": "a"}], "edges": [{"sourceStepId": "01a1d6f5-59e0-7465-9423-a145e95a45a1", "targetStepId": "01a1d6f5-59e0-7465-9423-a145e95a45a2"}]}}""", "Config.body.edges[0]: *")]
    [InlineData("""{"body": {"steps": [{"id": "01a1d6f5-59e0-7465-9423-a145e95a45a1", "key": "a"}], "edges": 4}}""", "Config.body.edges: It must be a list.")]
    public void Read_Malformed_ShouldFail(string config, string message)
    {
        var read = () => WorkflowInlineBody.Read(JsonNode.Parse(config)!.AsObject());

        read.Should().Throw<FormatException>().WithMessage(message + "*");
    }

    [Fact]
    public void Flatten_ShouldGiveTheStepsOfBodiesAtAnyDepth()
    {
        var inner = new JsonObject { ["items"] = "{{ input.lines }}", ["body"] = Body()["body"]!.DeepClone() };
        var outer = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "outer", NodeType = WorkflowNodeType.TryCatch, Config = new JsonObject { ["body"] = new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["id"] = Guid.CreateVersion7().ToString(), ["key"] = "loop", ["nodeType"] = (int)WorkflowNodeType.ForEach, ["config"] = inner }) } } };

        WorkflowInlineBody.Flatten([outer]).Select(s => s.Key).Should().Equal("outer", "loop", "fetch", "save");
    }

    [Fact]
    public void ForEach_WithABody_ShouldNotNeedAWorkflow()
        => ValidateNode(WorkflowNodeType.ForEach, ForEachConfig()).Should().BeEmpty();

    [Fact]
    public void ForEach_WithABodyAndAWorkflow_ShouldFail()
    {
        var config = ForEachConfig();

        config["workflowId"] = Guid.CreateVersion7().ToString();

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("either the steps inside it or another workflow");
    }

    [Fact]
    public void ForEach_WithoutABodyOrAWorkflow_ShouldStillNeedTheWorkflow()
        => ValidateNode(WorkflowNodeType.ForEach, new JsonObject { ["items"] = "{{ steps.load.result }}" }).Should().ContainSingle().Which.Should().Contain("Config.workflowId");

    [Fact]
    public void Body_ShouldBeCheckedWithTheRulesOfADefinition()
    {
        var config = ForEachConfig();

        // The second step reads a step that is not before it in the body.
        config["body"]!["steps"]![0]!["input"] = new JsonObject { ["x"] = "{{ steps.save.result }}" };

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("Config.body:").And.Contain("'save' is not a step before this step");
    }

    [Fact]
    public void Body_ShouldNotReadTheStepsAroundTheNode()
    {
        var config = ForEachConfig();

        // 'load' is before the ForEach, but the body runs in a run of its own: it reads its input instead.
        config["body"]!["steps"]![0]!["input"] = new JsonObject { ["x"] = "{{ steps.load.result }}" };

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("'load' is not a step before this step");
    }

    [Fact]
    public void Body_TaskWithoutAJob_ShouldPassInADraft_AndFailWhenPublished()
    {
        var config = ForEachConfig();

        config["body"]!["steps"]![0]!.AsObject().Remove("jobId");

        ValidateNode(WorkflowNodeType.ForEach, config).Should().BeEmpty();

        var definition = new WorkflowDefinition { Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "loop", StepName = "Loop", NodeType = WorkflowNodeType.TryCatch, Config = new JsonObject { ["body"] = config["body"]!.DeepClone() } }] };
        var jobs = WorkflowInlineBody.Flatten(definition.Steps).Where(s => s.JobId.HasValue).Select(s => s.JobId!.Value);

        WorkflowVersioning.Validate(definition, jobs).Should().ContainSingle().Which.Should().Be("Step 'Fetch', JobId: Task nodes must have a Job.");
    }

    [Fact]
    public void Body_WithAnInlineStep_ShouldFail()
    {
        var config = ForEachConfig();

        config["body"]!["steps"]![0]!["config"] = new JsonObject { ["inline"] = new JsonObject { ["workerId"] = "w", ["jobType"] = "T" } };

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("inline or app step");
    }

    [Fact]
    public void Body_WithALoop_ShouldFail()
    {
        var config = ForEachConfig();

        config["body"]!["edges"]!.AsArray().Add(new JsonObject { ["sourceStepId"] = _save.ToString(), ["targetStepId"] = _fetch.ToString() });

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("form a loop");
    }

    [Fact]
    public void Body_WithAStrayPort_ShouldFail()
    {
        var config = ForEachConfig();

        config["body"]!["edges"]![0]!["sourcePort"] = "approved";

        ValidateNode(WorkflowNodeType.ForEach, config).Should().ContainSingle().Which.Should().Contain("There is no port 'approved'");
    }

    #endregion

    #region TryCatch

    [Fact]
    public void TryCatch_WithABody_ShouldPass() => ValidateNode(WorkflowNodeType.TryCatch, Body()).Should().BeEmpty();

    [Fact]
    public void TryCatch_WithoutABody_ShouldFail()
        => ValidateNode(WorkflowNodeType.TryCatch, new JsonObject()).Should().ContainSingle().Which.Should().Be("Step 'Node', Config.body: A TryCatch needs the steps it tries.");

    [Fact]
    public void TryCatch_WithAnotherSetting_ShouldFail()
    {
        var config = Body();

        config["timeoutSeconds"] = 5;

        ValidateNode(WorkflowNodeType.TryCatch, config).Should().ContainSingle().Which.Should().Contain("Config.timeoutSeconds: A TryCatch has no such setting.");
    }

    [Theory]
    [InlineData("success", true)]
    [InlineData("error", true)]
    [InlineData("done", false)]
    public void TryCatch_Ports_ShouldBeSuccessAndError(string port, bool valid)
    {
        var errors = WorkflowDefinitionRules.Validate(
            [new() { TempId = "t", StepName = "Try", Key = "try", NodeType = WorkflowNodeType.TryCatch, Config = Body() }, new() { TempId = "b", StepName = "B", Key = "b", JobId = Guid.CreateVersion7() }],
            [new() { SourceTempId = "t", TargetTempId = "b", SourcePort = port }]);

        errors.Should().HaveCount(valid ? 0 : 1);
    }

    [Fact]
    public void TryCatch_ShouldWaitForItsBody_ThenTakeTheCatchBranchWhenItFails()
    {
        var steps = new Dictionary<Guid, WorkflowStepDefinition>();
        var edges = new List<WorkflowEdgeDefinition>();
        var tryId = Add(steps, WorkflowNodeType.TryCatch, "try");
        var next = Add(steps, WorkflowNodeType.Task, "next");
        var handler = Add(steps, WorkflowNodeType.Task, "handler");

        edges.Add(new() { SourceStepId = tryId, TargetStepId = next });
        edges.Add(new() { SourceStepId = tryId, TargetStepId = handler, SourcePort = "error" });

        var tasks = new Dictionary<Guid, WorkflowTaskState> { [next] = new(WorkflowStepStatus.Pending), [handler] = new(WorkflowStepStatus.Pending) };

        var waiting = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, steps, edges, tasks, _start.AddMinutes(1));

        waiting.Waiting.Should().ContainKey(tryId);
        waiting.Nodes[tryId].Status.Should().Be(WorkflowStepStatus.Running);
        waiting.Ready.Should().BeEmpty();

        var failed = new Dictionary<Guid, WorkflowNodeOutcome> { [tryId] = new(WorkflowStepStatus.Failed, "error", _start.AddMinutes(2), Error: "Step(s) failed: fetch") };
        var caught = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, steps, edges, tasks, _start.AddMinutes(3), recorded: failed);

        caught.Ready.Should().Equal(handler);
        caught.Skipped.Should().ContainKey(next);
        caught.HandledFailures.Should().Contain(tryId);
        caught.SkippedByFailure.Should().BeEmpty();
    }

    [Fact]
    public void TryCatch_WithoutACatchBranch_ShouldBlockWhatFollows()
    {
        var steps = new Dictionary<Guid, WorkflowStepDefinition>();
        var tryId = Add(steps, WorkflowNodeType.TryCatch, "try");
        var next = Add(steps, WorkflowNodeType.Task, "next");
        var edges = new List<WorkflowEdgeDefinition> { new() { SourceStepId = tryId, TargetStepId = next } };
        var tasks = new Dictionary<Guid, WorkflowTaskState> { [next] = new(WorkflowStepStatus.Pending) };
        var failed = new Dictionary<Guid, WorkflowNodeOutcome> { [tryId] = new(WorkflowStepStatus.Failed, "error", _start) };

        var plan = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, steps, edges, tasks, _start.AddMinutes(1), recorded: failed);

        plan.SkippedByFailure.Should().Contain(next);
        plan.HandledFailures.Should().BeEmpty();
    }

    [Fact]
    public void TryCatch_CanBeTurnedOff() => WorkflowRunPlanner.CanBeDisabled(WorkflowNodeType.TryCatch).Should().BeTrue();

    [Fact]
    public void Publish_ShouldCheckTheJobsOfTheBody()
    {
        var known = Guid.CreateVersion7();
        var config = Body();

        config["body"]!["steps"]![0]!["jobId"] = known.ToString();

        var definition = new WorkflowDefinition
        {
            Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "try", StepName = "Try", NodeType = WorkflowNodeType.TryCatch, Config = config }],
        };

        WorkflowVersioning.Validate(definition, [known]).Should().ContainSingle().Which.Should().Be("Step 'Save', JobId: The job does not exist.");
    }

    #endregion

    #region Pinned outputs

    [Fact]
    public void Pins_ShouldCompleteATaskWithThePinnedResult()
    {
        var (run, definition) = TestRun();

        TestWorkflowCommandHandler.ApplyPins(run, definition, new() { ["load"] = JsonNode.Parse("""{"rows":3}""") }, null, _start).Should().BeNull();

        var occurrence = run.StepOccurrences.Single(o => o.WorkflowStepId == definition.Steps[0].Id);

        occurrence.StepStatus.Should().Be(WorkflowStepStatus.Completed);
        occurrence.Status.Should().Be(JobOccurrenceStatus.Completed);
        occurrence.Result.Should().Be("""{"rows":3}""");
        run.StepOccurrences.Single(o => o.WorkflowStepId == definition.Steps[2].Id).StepStatus.Should().Be(WorkflowStepStatus.Pending);
    }

    [Fact]
    public void Pins_ShouldRecordANodeAsCompletedThroughItsUsualPort()
    {
        var (run, definition) = TestRun();

        TestWorkflowCommandHandler.ApplyPins(run, definition, new() { ["wait"] = JsonNode.Parse("""{"ok":true}""") }, null, _start).Should().BeNull();

        run.StepRuns.Should().ContainSingle().Which.Should().Match<WorkflowStepRun>(r => r.StepId == definition.Steps[1].Id && r.Status == WorkflowStepStatus.Completed && r.Port == "received" && r.Output == """{"ok":true}""" && r.Iteration == 0);

        // The planner takes the recorded node as it is: the step after it can start.
        var steps = definition.Steps.ToDictionary(s => s.Id);
        var tasks = run.StepOccurrences.ToDictionary(o => o.WorkflowStepId!.Value, WorkflowTaskState.From);
        var recorded = run.StepRuns.ToDictionary(r => r.StepId, r => new WorkflowNodeOutcome(r.Status, r.Port, r.EndedAt, Result: r.Output));

        tasks[definition.Steps[0].Id] = new WorkflowTaskState(WorkflowStepStatus.Completed, _start);

        WorkflowRunPlanner.Plan(run.Id, _start, steps, definition.Edges, tasks, _start.AddMinutes(1), recorded: recorded).Ready.Should().Equal(definition.Steps[2].Id);
    }

    [Fact]
    public void Pins_ShouldLeaveTheTestedStepToRun_AndIgnoreStepsTheTestDoesNotHold()
    {
        var (run, definition) = TestRun();

        TestWorkflowCommandHandler.ApplyPins(run, definition, new() { ["load"] = JsonNode.Parse("1"), ["gone"] = JsonNode.Parse("2") }, definition.Steps[0].Id, _start).Should().BeNull();

        run.StepOccurrences.Should().OnlyContain(o => o.StepStatus == WorkflowStepStatus.Pending);
        run.StepRuns.Should().BeEmpty();
    }

    [Fact]
    public void Pins_OfACondition_ShouldBeRefused()
    {
        var (run, definition) = TestRun();

        definition.Steps[1].NodeType = WorkflowNodeType.Condition;

        TestWorkflowCommandHandler.ApplyPins(run, definition, new() { ["wait"] = JsonNode.Parse("true") }, null, _start).Should().Contain("cannot be pinned");
    }

    [Fact]
    public void Pins_TooLarge_ShouldBeRefused()
    {
        var (run, definition) = TestRun();

        TestWorkflowCommandHandler.ApplyPins(run, definition, new() { ["load"] = JsonValue.Create(new string('x', TestWorkflowCommandHandler.MaxPinnedOutputLength)) }, null, _start).Should().Contain("longer than");
    }

    private static (WorkflowRun Run, WorkflowDefinition Definition) TestRun()
    {
        var load = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "load", StepName = "Load", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), Order = 1 };
        var wait = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "go" }, Order = 2 };
        var send = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "send", StepName = "Send", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), Order = 3 };
        var definition = new WorkflowDefinition
        {
            Steps = [load, wait, send],
            Edges = [new() { SourceStepId = load.Id, TargetStepId = send.Id }, new() { SourceStepId = wait.Id, TargetStepId = send.Id }],
        };

        var run = WorkflowRunFactory.Create(new Workflow { Id = Guid.CreateVersion7(), ProjectId = 1 }, definition, 1, "Test run", _start);

        return (run, definition);
    }

    #endregion

    private static Guid Add(Dictionary<Guid, WorkflowStepDefinition> steps, WorkflowNodeType type, string key)
    {
        var id = Guid.CreateVersion7();

        steps[id] = new WorkflowStepDefinition { Id = id, Key = key, StepName = key, NodeType = type, Config = type == WorkflowNodeType.TryCatch ? Body() : null };

        return id;
    }

    private static List<string> ValidateNode(WorkflowNodeType type, JsonObject config) => WorkflowDefinitionRules.Validate(
        [new() { TempId = "a", StepName = "A", Key = "load", JobId = Guid.CreateVersion7() }, new() { TempId = "n", StepName = "Node", Key = "node", NodeType = type, Config = config }],
        [new CreateWorkflowEdgeDto { SourceTempId = "a", TargetTempId = "n" }]);

    private static JsonObject ForEachConfig()
    {
        var config = Body();

        config["items"] = "{{ steps.load.result.orders }}";
        config["concurrency"] = 2;

        return config;
    }

    private static JsonObject Body() => JsonNode.Parse($$$"""
        {
          "body": {
            "steps": [
              { "id": "{{{_fetch}}}", "key": "fetch", "stepName": "Fetch", "nodeType": 0, "jobId": "{{{Guid.CreateVersion7()}}}", "input": { "id": "{{ input.id }}" } },
              { "id": "{{{_save}}}", "key": "save", "stepName": "Save", "nodeType": 0, "jobId": "{{{Guid.CreateVersion7()}}}", "input": { "data": "{{ steps.fetch.result }}" }, "policy": { "maxAttempts": 3, "backoff": "exponential", "backoffSeconds": 5 } }
            ],
            "edges": [ { "sourceStepId": "{{{_fetch}}}", "targetStepId": "{{{_save}}}" } ]
          }
        }
        """)!.AsObject();
}
