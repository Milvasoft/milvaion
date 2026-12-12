using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowTransformTests
{
    private const string _orders = """
        {
          "input": { "min": 10 },
          "steps": {
            "load": {
              "status": "Completed",
              "result": {
                "items": [
                  { "id": 1, "country": "TR", "amount": 5, "status": "new", "customer": { "name": "Ada" } },
                  { "id": 2, "country": "TR", "amount": 20, "status": "paid", "customer": { "name": "Bora" } },
                  { "id": 3, "country": "FR", "amount": 30, "status": "paid", "customer": { "name": "Cem" } }
                ]
              }
            }
          }
        }
        """;

    private static JsonObject Config(string json) => JsonNode.Parse(json).AsObject();

    private static JsonNode Run(string config, string document = _orders) => JsonNode.Parse(WorkflowTransform.Run(Config(config), document) ?? "null");

    #region JSONata

    [Fact]
    public void Jsonata_ShouldReadStepsAndInput()
    {
        var result = Run("""{ "mode": "jsonata", "expression": "$sum(steps.load.result.items[amount >= $$.input.min].amount)" }""");

        result.GetValue<decimal>().Should().Be(50);
    }

    [Fact]
    public void Jsonata_WithoutMode_ShouldBeTheDefault()
    {
        var result = Run("""{ "expression": "steps.load.result.items.id" }""");

        result.AsArray().Select(n => n.GetValue<int>()).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void Jsonata_ThatGivesNothing_ShouldReturnNull()
        => WorkflowTransform.Run(Config("""{ "expression": "steps.nothing.result" }"""), _orders).Should().BeNull();

    [Theory]
    [InlineData("""{ "expression": "" }""")]
    [InlineData("""{ "expression": "steps.load.result.items[" }""")]
    [InlineData("""{ "mode": "sql", "expression": "x" }""")]
    public void Validate_ShouldRefuseBadConfiguration(string config)
    {
        var act = () => WorkflowTransform.Validate(Config(config));

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Evaluate_ThatFails_ShouldThrowFormatException()
    {
        var act = () => WorkflowTransform.Evaluate("$number(\"abc\") + $error(\"boom\")", _orders);

        act.Should().Throw<FormatException>();
    }

    #endregion

    #region Filter, map, aggregate

    [Fact]
    public void Filter_ShouldKeepMatchingItems()
    {
        var result = Run("""
            { "mode": "filter", "source": "steps.load.result.items", "match": "all",
              "conditions": [ { "field": "status", "operator": "eq", "value": "paid" }, { "field": "amount", "operator": "gt", "value": 25 } ] }
            """);

        result.AsArray().Select(n => n["id"].GetValue<int>()).Should().Equal(3);
    }

    [Fact]
    public void Filter_WithAny_ShouldKeepItemsMatchingOneCondition()
    {
        var result = Run("""
            { "mode": "filter", "source": "steps.load.result.items", "match": "any",
              "conditions": [ { "field": "country", "operator": "eq", "value": "FR" }, { "field": "customer.name", "operator": "startsWith", "value": "Ad" } ] }
            """);

        result.AsArray().Select(n => n["id"].GetValue<int>()).Should().Equal(1, 3);
    }

    [Fact]
    public void Filter_WithOneMatch_ShouldStillGiveAList()
    {
        var result = Run("""{ "mode": "filter", "source": "steps.load.result.items", "conditions": [ { "field": "id", "operator": "eq", "value": 2 } ] }""");

        result.Should().BeOfType<JsonArray>();
        result.AsArray().Should().HaveCount(1);
    }

    [Fact]
    public void Map_ShouldPickFields()
    {
        var result = Run("""{ "mode": "map", "source": "steps.load.result.items", "fields": [ { "name": "id", "path": "id" }, { "name": "who", "path": "customer.name" } ] }""");

        result.AsArray()[1].ToJsonString().Should().Be("""{"id":2,"who":"Bora"}""");
    }

    [Fact]
    public void Aggregate_ShouldSummarise()
    {
        var result = Run("""
            { "mode": "aggregate", "source": "steps.load.result.items",
              "aggregations": [ { "name": "n", "function": "count" }, { "name": "total", "function": "sum", "field": "amount" }, { "name": "max", "function": "max", "field": "amount" } ] }
            """);

        result["n"].GetValue<int>().Should().Be(3);
        result["total"].GetValue<decimal>().Should().Be(55);
        result["max"].GetValue<decimal>().Should().Be(30);
    }

    [Fact]
    public void Aggregate_WithGroupBy_ShouldGiveOneRowPerGroup()
    {
        var result = Run("""
            { "mode": "aggregate", "source": "steps.load.result.items", "groupBy": "country",
              "aggregations": [ { "name": "total", "function": "sum", "field": "amount" } ] }
            """);

        var rows = result.AsArray().ToDictionary(r => r["country"].GetValue<string>(), r => r["total"].GetValue<decimal>());

        rows.Should().BeEquivalentTo(new Dictionary<string, decimal> { ["TR"] = 25, ["FR"] = 30 });
    }

    [Fact]
    public void Aggregate_WithGroupBy_ShouldGroupItemsWithoutTheFieldUnderNull()
    {
        const string document = """
            { "steps": { "load": { "result": { "items": [
              { "country": "TR", "amount": 5 }, { "amount": 7 }, { "country": null, "amount": 1 }, { "country": "TR", "amount": 2 }
            ] } } } }
            """;

        var result = Run("""
            { "mode": "aggregate", "source": "steps.load.result.items", "groupBy": "country",
              "aggregations": [ { "name": "total", "function": "sum", "field": "amount" }, { "name": "n", "function": "count" } ] }
            """, document).AsArray();

        result.Should().HaveCount(2);
        result[0].ToJsonString().Should().Be("""{"country":"TR","total":7,"n":2}""");
        result[1].ToJsonString().Should().Be("""{"country":null,"total":8,"n":2}""");
    }

    [Fact]
    public void Aggregate_WithGroupBy_WhereOneItemLacksTheField_ShouldKeepIt()
    {
        const string document = """{ "items": [ { "amount": 3 } ] }""";

        var result = Run("""
            { "mode": "aggregate", "source": "items", "groupBy": "city",
              "aggregations": [ { "name": "total", "function": "sum", "field": "amount" } ] }
            """, document).AsArray();

        result.Should().ContainSingle().Which.ToJsonString().Should().Be("""{"city":null,"total":3}""");
    }

    [Fact]
    public void Aggregate_OverNothing_ShouldGiveEveryNameAValue()
    {
        var result = Run("""
            { "mode": "aggregate", "source": "steps.load.result.items",
              "aggregations": [
                { "name": "n", "function": "count" }, { "name": "total", "function": "sum", "field": "amount" },
                { "name": "avg", "function": "avg", "field": "amount" }, { "name": "min", "function": "min", "field": "amount" },
                { "name": "max", "function": "max", "field": "amount" }, { "name": "first", "function": "first", "field": "amount" },
                { "name": "last", "function": "last", "field": "amount" }, { "name": "list", "function": "list", "field": "amount" },
                { "name": "distinct", "function": "distinct", "field": "amount" } ] }
            """, """{ "steps": { "load": { "result": { "items": [] } } } }""");

        result.ToJsonString().Should().Be("""{"n":0,"total":0,"avg":null,"min":null,"max":null,"first":null,"last":null,"list":[],"distinct":[]}""");
    }

    [Fact]
    public void Aggregate_OverItemsWithoutTheField_ShouldSumToZero()
    {
        var result = Run("""
            { "mode": "aggregate", "source": "items", "groupBy": "kind",
              "aggregations": [ { "name": "total", "function": "sum", "field": "amount" }, { "name": "top", "function": "max", "field": "amount" } ] }
            """, """{ "items": [ { "kind": "a" }, { "kind": "a", "amount": 4 }, { "kind": "b" } ] }""").AsArray();

        result.Select(r => r.ToJsonString()).Should().Equal("""{"kind":"a","total":4,"top":4}""", """{"kind":"b","total":0,"top":null}""");
    }

    [Fact]
    public void Aggregate_WithGroupBy_ThatHasTheNameOfAnAggregation_ShouldBeRefused()
    {
        var act = () => WorkflowTransform.Validate(Config("""
            { "mode": "aggregate", "groupBy": "address.city", "aggregations": [ { "name": "city", "function": "count" } ] }
            """));

        act.Should().Throw<FormatException>().WithMessage("*'city' is used twice*");
    }

    [Fact]
    public void Document_WithAnIntegerLargerThan64Bits_ShouldStillBeRead()
    {
        const string document = """{ "steps": { "big": { "result": { "value": 1000000000000000000000000000000, "name": "ü" } } }, "input": { "n": 2 } }""";

        var result = Run("""{ "mode": "jsonata", "expression": "{ 'n': input.n * 2, 'big': steps.big.result.value > 1, 'name': steps.big.result.name }" }""", document);

        result.ToJsonString().Should().Be("""{"n":4,"big":true,"name":"ü"}""".Replace("ü", "\\u00FC"));
    }

    [Fact]
    public void Document_WithANegativeIntegerLargerThan64Bits_ShouldStillBeRead()
    {
        var result = Run("""{ "mode": "jsonata", "expression": "items[0] < 0" }""", """{ "items": [ -99999999999999999999999 ] }""");

        result.GetValue<bool>().Should().BeTrue();
    }

    [Fact]
    public void Document_ThatIsNotJson_ShouldStillBeRefused()
    {
        var act = () => WorkflowTransform.Run(Config("""{ "mode": "jsonata", "expression": "a" }"""), """{ "a": 1000000000000000000000000000000, """);

        act.Should().Throw<FormatException>().WithMessage("*not valid JSON*");
    }

    [Theory]
    [InlineData("""{ "mode": "filter", "source": "steps.load.result.items", "conditions": [] }""")]
    [InlineData("""{ "mode": "filter", "conditions": [ { "field": "a", "operator": "like" } ] }""")]
    [InlineData("""{ "mode": "filter", "conditions": [ { "field": "a`b" } ] }""")]
    [InlineData("""{ "mode": "map", "fields": [ { "name": "a", "path": "x" }, { "name": "a", "path": "y" } ] }""")]
    [InlineData("""{ "mode": "aggregate", "aggregations": [ { "name": "t", "function": "sum" } ] }""")]
    [InlineData("""{ "mode": "aggregate", "aggregations": [ { "name": "t", "function": "median", "field": "a" } ] }""")]
    public void SimpleModes_ShouldRefuseBadConfiguration(string config)
    {
        var act = () => WorkflowTransform.BuildExpression(Config(config));

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void SimpleModes_ShouldNotInjectExpressions()
    {
        // A value that looks like JSONata is compared as text.
        var result = Run("""{ "mode": "filter", "source": "steps.load.result.items", "conditions": [ { "field": "status", "operator": "eq", "value": "\" or true or \"" } ] }""");

        result.AsArray().Should().BeEmpty();
    }

    #endregion

    #region Limits

    [Fact]
    public void Expression_LongerThanTheLimit_ShouldBeRefused()
    {
        var limits = WorkflowTransformLimits.Default with { MaxExpressionLength = 10 };

        var act = () => WorkflowTransform.Evaluate("steps.load.result.items", _orders, limits);

        act.Should().Throw<FormatException>().WithMessage("*10*");
    }

    [Fact]
    public void Input_LargerThanTheLimit_ShouldBeRefused()
    {
        var limits = WorkflowTransformLimits.Default with { MaxInputBytes = 100 };

        var act = () => WorkflowTransform.Evaluate("input", _orders, limits);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Output_LargerThanTheLimit_ShouldBeRefused()
    {
        var limits = WorkflowTransformLimits.Default with { MaxOutputBytes = 20 };

        var act = () => WorkflowTransform.Evaluate("steps.load.result.items", _orders, limits);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void Evaluation_ThatRunsTooLong_ShouldTimeOut()
    {
        var limits = WorkflowTransformLimits.Default with { Timeout = TimeSpan.FromMilliseconds(200) };

        var act = () => WorkflowTransform.Evaluate("$count([1..2000000].($ * 2))", "{}", limits);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void DeepRecursion_ShouldBeStopped()
    {
        var act = () => WorkflowTransform.Evaluate("($f := function($n) { $n = 0 ? 0 : 1 + $f($n - 1) }; $f(100000))", "{}");

        act.Should().Throw<FormatException>();
    }

    #endregion

    #region In a run

    [Fact]
    public void Planner_ShouldCompleteATransformWithItsResult()
    {
        var steps = new Dictionary<Guid, WorkflowStepDefinition>();
        var edges = new List<WorkflowEdgeDefinition>();
        var tasks = new Dictionary<Guid, WorkflowTaskState>();
        var start = new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc);

        var load = Add(steps, WorkflowNodeType.Task, "load", null);
        tasks[load] = new WorkflowTaskState(WorkflowStepStatus.Completed, start, """{ "items": [ { "amount": 2 }, { "amount": 3 } ] }""");

        var shape = Add(steps, WorkflowNodeType.Transform, "shape", """{ "expression": "$sum(steps.load.result.items.amount)" }""");
        var broken = Add(steps, WorkflowNodeType.Transform, "broken", """{ "expression": "$error('no')" }""");

        edges.Add(new WorkflowEdgeDefinition { SourceStepId = load, TargetStepId = shape });
        edges.Add(new WorkflowEdgeDefinition { SourceStepId = load, TargetStepId = broken });

        var plan = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), start, steps, edges, tasks, start.AddMinutes(1));

        plan.Nodes[shape].Status.Should().Be(WorkflowStepStatus.Completed);
        plan.Nodes[shape].Port.Should().Be("success");
        plan.Nodes[shape].Result.Should().Be("5");
        plan.Nodes[broken].Status.Should().Be(WorkflowStepStatus.Failed);
    }

    [Fact]
    public void Rules_ShouldCheckATransformConfiguration()
    {
        static List<string> Validate(string config) => WorkflowDefinitionRules.Validate(
            [new() { TempId = "a", StepName = "A", Key = "load" }, new() { TempId = "t", StepName = "T", Key = "t", NodeType = WorkflowNodeType.Transform, Config = Config(config) }],
            [new() { SourceTempId = "a", TargetTempId = "t" }]);

        WorkflowDefinitionRules.Validate(
            [new() { TempId = "a", StepName = "A", Key = "load" }, new() { TempId = "t", StepName = "T", Key = "t", NodeType = WorkflowNodeType.Transform, Config = Config("""{ "expression": "steps.load.result" }""") }],
            [new() { SourceTempId = "a", TargetTempId = "t" }]).Should().BeEmpty();

        Validate("""{ "expression": "input[" }""").Should().Contain(e => e.Contains("Config.expression"));
    }

    private static Guid Add(Dictionary<Guid, WorkflowStepDefinition> steps, WorkflowNodeType type, string key, string config)
    {
        var id = Guid.CreateVersion7();

        steps[id] = new WorkflowStepDefinition { Id = id, Key = key, NodeType = type, StepName = key, Config = config == null ? null : Config(config) };

        return id;
    }

    #endregion
}
