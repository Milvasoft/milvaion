using FluentAssertions;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Features.Workflows.UpdateWorkflow;
using Fulow.Application.Workflows;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using Milvasoft.Types.Structs;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ApplicationTests.Workflows;

public class WorkflowDefinitionRulesTests
{
    // a -> gate -> later
    private static readonly List<CreateWorkflowEdgeDto> _edges =
    [
        new() { SourceTempId = "a", TargetTempId = "gate" },
        new() { SourceTempId = "gate", TargetTempId = "later", SourcePort = "true" },
    ];

    [Theory]
    [InlineData("{{ steps.load.result.count > 1 }}")]
    [InlineData(" {{ steps.load.status == 'Completed' && run.id != null }} ")]
    [InlineData("{{ true }}")]
    public void Condition_Valid_ShouldPass(string expression) => Validate(Config(expression)).Should().BeEmpty();

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"expression\": 5}")]
    [InlineData("{\"expression\": \" \"}")]
    [InlineData("{\"expression\": \"true\"}")]
    [InlineData("{\"expression\": \"{{ true }} {{ true }}\"}")]
    [InlineData("{\"expression\": \"x {{ true }}\"}")]
    [InlineData("{\"expression\": \"{{ 1 + }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.missing.result }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.later_step.result }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.gate.result }}\"}")]
    [InlineData("{\"expression\": \"{{secret:db}}\"}")]
    public void Condition_Invalid_ShouldNameTheStepAndTheField(string config)
        => Validate(Json(config)).Should().ContainSingle().Which.Should().StartWith("Step 'Gate', Config.expression: ");

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"amount\":\"{{ steps.load.result.total }}\",\"deep\":[{\"x\":\"{{ input.id }}\"}],\"secret\":\"{{secret:db}}\",\"n\":1}")]
    public void Input_Valid_ShouldPass(string input) => Validate(Config("{{ true }}"), Node(input)).Should().BeEmpty();

    [Theory]
    [InlineData("[]", "Input: ")]
    [InlineData("\"text\"", "Input: ")]
    [InlineData("{\"a\":{\"b\":[1,\"{{ nope }}\"]}}", "Input.a.b[1]: ")]
    [InlineData("{\"a\":\"{{ steps.missing.result }}\"}", "Input.a: ")]
    [InlineData("{\"a\":\"{{ steps.later_step.result }}\"}", "Input.a: ")]
    public void Input_Invalid_ShouldNameTheStepAndTheField(string input, string field)
        => Validate(Config("{{ true }}"), Node(input)).Should().ContainSingle().Which.Should().StartWith($"Step 'Later', {field}");

    [Theory]
    [InlineData("Load")]
    [InlineData("1load")]
    [InlineData("load-it")]
    [InlineData("load\n")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void Key_Invalid_ShouldFail(string key)
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", Key = key }], []).Should().ContainSingle().Which.Should().StartWith("Step 'X', Key: ");

    [Fact]
    public void Key_UsedTwice_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", Key = "same" }, new() { TempId = "y", StepName = "Y", Key = "same" }], [])
                                  .Should().ContainSingle().Which.Should().StartWith("Step 'Y', Key: ");

    [Fact]
    public void NodeType_Unknown_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", NodeType = (WorkflowNodeType)99 }], []).Should().ContainSingle().Which.Should().StartWith("Step 'X', NodeType: ");

    [Theory]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ true }}\"}]}")]
    [InlineData(WorkflowNodeType.Merge, null)]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"any\"}")]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"count\",\"count\":1}")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":0.5}")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":\"{{ steps.load.result.wait }}\"}")]
    [InlineData(WorkflowNodeType.Delay, "{\"until\":\"2026-12-02T10:00:00Z\"}")]
    [InlineData(WorkflowNodeType.Delay, "{\"until\":\"{{ steps.load.result.at }}\"}")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"order.paid\"}")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"order.paid\",\"correlation\":\"{{ steps.load.result.id }}\",\"timeoutSeconds\":3600}")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"Pay {{ steps.load.result.total }}\",\"approverRoles\":[\"finance\"]}")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"message\":\"m\",\"allowLinkDecision\":true,\"channels\":[\"ops\"],\"timeoutSeconds\":60,\"form\":{\"type\":\"object\"}}")]
    [InlineData(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\"}")]
    [InlineData(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"version\":3}")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ steps.load.result.orders }}\"}")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ steps.load.result.orders }}\",\"concurrency\":50,\"version\":2}")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":\"main\",\"instructions\":\"Sort the orders.\"}")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":\"main\",\"instructions\":\"Go.\",\"maxTurns\":5,\"tools\":[{\"kind\":\"Mcp\",\"name\":\"ops\",\"url\":\"https://mcp.example.com\",\"mcpTools\":[\"read\"],\"headers\":{\"Authorization\":\"{{secret:ops}}\"}}],\"approveTools\":[]}")]
    public void Node_Valid_ShouldPass(WorkflowNodeType type, string config) => ValidateNode(type, config).Should().BeEmpty();

    [Theory]
    [InlineData(WorkflowNodeType.Switch, null, "Config.cases: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[]}", "Config.cases: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[5]}", "Config.cases[0].port: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"default\",\"expression\":\"{{ true }}\"}]}", "Config.cases[0].port: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ true }}\"},{\"port\":\"a\",\"expression\":\"{{ true }}\"}]}", "Config.cases[1].port: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"a\",\"expression\":\"true\"}]}", "Config.cases[0].expression: ")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ steps.nope.status }}\"}]}", "Config.cases[0].expression: ")]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"some\"}", "Config.mode: ")]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"count\"}", "Config.count: ")]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"count\",\"count\":0}", "Config.count: ")]
    [InlineData(WorkflowNodeType.Merge, "{\"mode\":\"count\",\"count\":2}", "Config.count: ")]
    [InlineData(WorkflowNodeType.Delay, null, "Config: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":1,\"until\":\"2026-12-02\"}", "Config: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":-1}", "Config.seconds: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":1e15}", "Config.seconds: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":31622401}", "Config.seconds: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":\"5\"}", "Config.seconds: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"until\":\"tomorrow\"}", "Config.until: ")]
    [InlineData(WorkflowNodeType.Delay, "{\"until\":5}", "Config.until: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, null, "Config.eventName: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\" \"}", "Config.eventName: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"{{ input.x }}\"}", "Config.eventName: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"e\",\"correlation\":5}", "Config.correlation: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"e\",\"correlation\":\"{{ steps.nope.result }}\"}", "Config.correlation: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"e\",\"timeoutSeconds\":0}", "Config.timeoutSeconds: ")]
    [InlineData(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"e\",\"timeoutSeconds\":\"5\"}", "Config.timeoutSeconds: ")]
    [InlineData(WorkflowNodeType.Approval, null, "Config.title: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\"}", "Config.approverRoles: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"allowLinkDecision\":true}", "Config.channels: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"allowLinkDecision\":true,\"channels\":[]}", "Config.channels: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"approverRoles\":\"finance\"}", "Config.approverRoles: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"approverRoles\":[\"a\"],\"allowLinkDecision\":\"yes\"}", "Config.allowLinkDecision: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"approverRoles\":[\"a\"],\"form\":{\"type\":\"thing\"}}", "Config.form: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"t\",\"approverRoles\":[\"a\"],\"channels\":[5]}", "Config.channels: ")]
    [InlineData(WorkflowNodeType.Approval, "{\"title\":\"{{ steps.nope.result }}\",\"approverRoles\":[\"a\"]}", "Config.title: ")]
    [InlineData(WorkflowNodeType.SubWorkflow, null, "Config.workflowId: ")]
    [InlineData(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"orders\"}", "Config.workflowId: ")]
    [InlineData(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"version\":0}", "Config.version: ")]
    [InlineData(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"timeoutSeconds\":60}", "Config.timeoutSeconds: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"items\":\"{{ steps.load.result.orders }}\"}", "Config.workflowId: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\"}", "Config.items: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"orders\"}", "Config.items: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ steps.nope.result }}\"}", "Config.items: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ steps.load.result }}\",\"concurrency\":51}", "Config.concurrency: ")]
    [InlineData(WorkflowNodeType.ForEach, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ steps.load.result }}\",\"timeoutSeconds\":5}", "Config.timeoutSeconds: ")]
    [InlineData(WorkflowNodeType.Agent, "{\"instructions\":\"Go.\"}", "Config.connection: ")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":\"main\",\"instructions\":\"Use {{ steps.load.result }}\"}", "Config.instructions: ")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":\"main\",\"instructions\":\"Go.\",\"maxTurns\":0}", "Config.maxTurns: ")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":\"main\",\"instructions\":\"Go.\",\"approveTools\":[\"nope\"]}", "Config.approveTools: ")]
    [InlineData(WorkflowNodeType.Agent, "{\"connection\":5}", "Config: ")]
    public void Node_Invalid_ShouldNameTheField(WorkflowNodeType type, string config, string field)
        => ValidateNode(type, config).Should().ContainSingle().Which.Should().StartWith($"Step 'Node', {field}");

    [Theory]
    [InlineData(WorkflowNodeType.Task, "success", true)]
    [InlineData(WorkflowNodeType.Task, "error", true)]
    [InlineData(WorkflowNodeType.Task, null, true)]
    [InlineData(WorkflowNodeType.Task, "true", false)]
    [InlineData(WorkflowNodeType.Condition, "false", true)]
    [InlineData(WorkflowNodeType.Condition, "error", false)]
    [InlineData(WorkflowNodeType.Switch, "a", true)]
    [InlineData(WorkflowNodeType.Switch, "default", true)]
    [InlineData(WorkflowNodeType.Switch, "b", false)]
    [InlineData(WorkflowNodeType.Merge, "out", true)]
    [InlineData(WorkflowNodeType.Delay, "success", false)]
    [InlineData(WorkflowNodeType.WaitForEvent, "received", true)]
    [InlineData(WorkflowNodeType.WaitForEvent, "timeout", true)]
    [InlineData(WorkflowNodeType.WaitForEvent, "out", false)]
    [InlineData(WorkflowNodeType.Approval, "approved", true)]
    [InlineData(WorkflowNodeType.Approval, "rejected", true)]
    [InlineData(WorkflowNodeType.Approval, "timeout", true)]
    [InlineData(WorkflowNodeType.Approval, "received", false)]
    [InlineData(WorkflowNodeType.SubWorkflow, "success", true)]
    [InlineData(WorkflowNodeType.SubWorkflow, "error", true)]
    [InlineData(WorkflowNodeType.SubWorkflow, "timeout", false)]
    [InlineData(WorkflowNodeType.ForEach, "done", true)]
    [InlineData(WorkflowNodeType.Agent, "success", true)]
    [InlineData(WorkflowNodeType.Agent, "error", true)]
    [InlineData(WorkflowNodeType.Agent, "done", false)]
    [InlineData(WorkflowNodeType.ForEach, "error", true)]
    [InlineData(WorkflowNodeType.ForEach, "success", false)]
    public void Port_ShouldExistOnTheSource(WorkflowNodeType type, string port, bool valid)
    {
        var config = type switch
        {
            WorkflowNodeType.Condition => "{\"expression\":\"{{ true }}\"}",
            WorkflowNodeType.Switch => "{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ true }}\"}]}",
            WorkflowNodeType.Delay => "{\"seconds\":1}",
            WorkflowNodeType.WaitForEvent => "{\"eventName\":\"e\"}",
            WorkflowNodeType.Approval => "{\"title\":\"t\",\"approverRoles\":[\"a\"]}",
            WorkflowNodeType.SubWorkflow => "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\"}",
            WorkflowNodeType.Agent => "{\"connection\":\"main\",\"instructions\":\"Go.\"}",
            WorkflowNodeType.ForEach => "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"items\":\"{{ input.list }}\"}",
            _ => null,
        };

        var errors = WorkflowDefinitionRules.Validate(
            [new() { TempId = "n", StepName = "Node", NodeType = type, Config = Json(config) }, new() { TempId = "t", StepName = "Target" }],
            [new() { SourceTempId = "n", TargetTempId = "t", SourcePort = port }]);

        if (valid)
            errors.Should().BeEmpty();
        else
            errors.Should().ContainSingle().Which.Should().StartWith("Step 'Node', SourcePort: ");
    }

    public static TheoryData<WorkflowStepPolicy, string> BadPolicies => new()
    {
        { new WorkflowStepPolicy { MaxAttempts = 0 }, "maxAttempts" },
        { new WorkflowStepPolicy { MaxAttempts = 101 }, "maxAttempts" },
        { new WorkflowStepPolicy { BackoffSeconds = -1 }, "backoffSeconds" },
        { new WorkflowStepPolicy { MaxBackoffSeconds = 0 }, "maxBackoffSeconds" },
        { new WorkflowStepPolicy { TimeoutSeconds = 0 }, "timeoutSeconds" },
        { new WorkflowStepPolicy { Backoff = (WorkflowBackoff)9 }, "backoff" },
        { new WorkflowStepPolicy { RetryOn = (WorkflowRetryOn)9 }, "retryOn" },
    };

    [Theory]
    [MemberData(nameof(BadPolicies))]
    public void Policy_Invalid_ShouldNameTheField(WorkflowStepPolicy policy, string field)
        => WorkflowDefinitionRules.Validate([new() { TempId = "t", StepName = "T", Policy = policy }], []).Should().ContainSingle().Which.Should().StartWith($"Step 'T', Policy.{field}: ");

    [Fact]
    public void Policy_Valid_ShouldPass()
        => WorkflowDefinitionRules.Validate([new() { TempId = "t", StepName = "T", Policy = new() { MaxAttempts = 5, BackoffSeconds = 10, MaxBackoffSeconds = 60, TimeoutSeconds = 30 } }], []).Should().BeEmpty();

    [Fact]
    public void Validators_ShouldRejectABadCondition()
    {
        var steps = Steps(Config("nonsense"), null);

        new CreateWorkflowCommandValidator().Validate(new CreateWorkflowCommand { Name = "W", Steps = steps, Edges = _edges })
                                            .Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', Config.expression: "));

        new UpdateWorkflowCommandValidator().Validate(new UpdateWorkflowCommand
        {
            WorkflowId = Guid.CreateVersion7(),
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = _edges, IsUpdated = true },
        }).Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', Config.expression: "));
    }

    [Fact]
    public void Delay_OfAYear_ShouldPass() => ValidateNode(WorkflowNodeType.Delay, "{\"seconds\":31622400}").Should().BeEmpty();

    [Theory]
    [InlineData(WorkflowNodeType.Condition)]
    [InlineData(WorkflowNodeType.Switch)]
    [InlineData(WorkflowNodeType.Merge)]
    public void Disabled_OnANodeThatCannotBeTurnedOff_ShouldFail(WorkflowNodeType type)
    {
        var config = type switch
        {
            WorkflowNodeType.Condition => Config("{{ true }}"),
            WorkflowNodeType.Switch => Json("{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ true }}\"}]}"),
            _ => null,
        };

        WorkflowDefinitionRules.Validate([new() { TempId = "n", StepName = "Node", NodeType = type, Config = config, Disabled = true }], [])
            .Should().ContainSingle().Which.Should().StartWith("Step 'Node', Disabled: ");
    }

    [Fact]
    public void Disabled_OnATask_ShouldPass()
        => WorkflowDefinitionRules.Validate([new() { TempId = "n", StepName = "Node", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), Disabled = true }], [])
                                  .Should().BeEmpty();

    [Fact]
    public void EdgeConfig_ThatIsNotJson_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "a", StepName = "A", JobId = Guid.CreateVersion7() }, new() { TempId = "b", StepName = "B", JobId = Guid.CreateVersion7() }],
                                            [new() { TempId = "e", SourceTempId = "a", TargetTempId = "b", EdgeConfigJson = "{oops" }])
                                  .Should().ContainSingle().Which.Should().Be("Step 'A', Edge 'e', EdgeConfigJson: It must be JSON.");

    private static List<string> Validate(JsonObject gateConfig, JsonNode laterInput = null) => WorkflowDefinitionRules.Validate(Steps(gateConfig, laterInput), _edges);

    private static List<string> ValidateNode(WorkflowNodeType type, string config) => WorkflowDefinitionRules.Validate(
        [new() { TempId = "a", StepName = "A", Key = "load" }, new() { TempId = "n", StepName = "Node", NodeType = type, Config = Json(config) }],
        [new() { SourceTempId = "a", TargetTempId = "n" }]);

    private static JsonObject Config(string expression) => new() { ["expression"] = expression };

    private static JsonObject Json(string json) => Node(json) as JsonObject;

    private static JsonNode Node(string json) => json == null ? null : JsonNode.Parse(json);

    private static List<CreateWorkflowStepDto> Steps(JsonObject gateConfig, JsonNode laterInput) =>
    [
        new() { TempId = "a", StepName = "A", Key = "load", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7() },
        new() { TempId = "gate", StepName = "Gate", Key = "gate", NodeType = WorkflowNodeType.Condition, Config = gateConfig },
        new() { TempId = "later", StepName = "Later", Key = "later_step", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), Input = laterInput },
    ];

    [Fact]
    public void RateLimits_OnATask_ShouldPass()
        => WorkflowDefinitionRules.Validate([new() { TempId = "t", StepName = "T", JobId = Guid.CreateVersion7(), RateLimits = [new() { Name = "stripe-api", Key = "{{ input.customerId }}", Units = 2 }] }], [])
                                  .Should().BeEmpty();

    public static TheoryData<List<RateLimitUse>> BadRateLimits => new()
    {
        new List<RateLimitUse> { new() { Name = "Not A Name!" } },
        new List<RateLimitUse> { new() { Name = "api", Units = 0 } },
        new List<RateLimitUse> { new() { Name = "api" }, new() { Name = "api" } },
        new List<RateLimitUse> { new() { Name = "api", Key = "{{ input." } },
    };

    [Theory]
    [MemberData(nameof(BadRateLimits))]
    public void RateLimits_Invalid_ShouldNameTheField(List<RateLimitUse> uses)
        => WorkflowDefinitionRules.Validate([new() { TempId = "t", StepName = "T", JobId = Guid.CreateVersion7(), RateLimits = uses }], [])
                                  .Should().ContainSingle().Which.Should().StartWith("Step 'T', RateLimits: ");

    [Fact]
    public void RateLimits_OnADelay_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "d", StepName = "Wait", NodeType = WorkflowNodeType.Delay, Config = JsonNode.Parse("{\"seconds\":5}")!.AsObject(), RateLimits = [new() { Name = "api" }] }], [])
                                  .Should().ContainSingle().Which.Should().StartWith("Step 'Wait', RateLimits: ");
}
