using FluentAssertions;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvaion.Application.KeyValue;
using Milvaion.Application.Workflows;
using Milvaion.Application.Workflows.Expressions;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.KeyValue;

public class KvWorkflowTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static WorkflowExpressionContext Context(string input = """{"id": 17}""")
        => new(Guid.NewGuid(), _now.UtcDateTime, key => key == "fetch" ? new WorkflowStepData(WorkflowStepStatus.Completed, """{"rows": 3}""") : null, input);

    private static JsonNode Evaluate(string template, Func<string, string, string> lookup)
    {
        using var scope = KvExpressions.Use(lookup);

        var parsed = ExpressionTemplate.Parse(template);

        return parsed.Evaluate(Context().For(parsed), _now);
    }

    #region kv() expression

    [Fact]
    public void Kv_ShouldReadTheValueOfTheDefaultNamespace()
        => Evaluate("{{ kv('last-id') + 1 }}", (ns, key) => ns == "default" && key == "last-id" ? "41" : null).GetValue<decimal>().Should().Be(42);

    [Fact]
    public void Kv_ShouldReadAnotherNamespace_AndObjects()
        => Evaluate("{{ kv('cursor', 'Orders').page }}", (ns, key) => ns == "orders" && key == "cursor" ? """{"page": 5}""" : null).GetValue<int>().Should().Be(5);

    [Fact]
    public void Kv_OfAMissingKey_ShouldBeNull()
        => Evaluate("{{ kv('nothing') ?? 'none' }}", (_, _) => null).GetValue<string>().Should().Be("none");

    [Fact]
    public void Kv_WithoutAStore_ShouldBeNull()
    {
        var parsed = ExpressionTemplate.Parse("{{ kv('x') ?? 0 }}");

        parsed.Evaluate(Context().For(parsed), _now).GetValue<int>().Should().Be(0);
    }

    [Theory]
    [InlineData("{{ kv(input.key) }}")]
    [InlineData("{{ kv('a', input.ns) }}")]
    [InlineData("{{ kv() }}")]
    [InlineData("{{ kv('a', 'b', 'c') }}")]
    public void Kv_ShouldTakeOnlyQuotedText(string template)
        => FluentActions.Invoking(() => ExpressionTemplate.Parse(template)).Should().Throw<ExpressionException>();

    [Fact]
    public void Keys_ShouldListEveryKvCall()
        => KvExpressions.Keys(ExpressionTemplate.Parse("{{ kv('a') }}-{{ upper(kv('b', 'Ns')) }}-{{ kv('a') }}")).Should().BeEquivalentTo([("default", "a"), ("ns", "b")]);

    #endregion

    #region KV node

    [Fact]
    public void Validate_ShouldAcceptAValidNode()
        => FluentActions.Invoking(() => WorkflowKvNodes.Validate(new JsonObject { ["operation"] = "set", ["key"] = "last-{{ input.id }}", ["value"] = "{{ steps.fetch.result.rows }}" })).Should().NotThrow();

    [Theory]
    [InlineData("""{"operation": "rename", "key": "k"}""", "Config.operation")]
    [InlineData("""{"operation": "get"}""", "Config.key")]
    [InlineData("""{"operation": "get", "key": "has space"}""", "Config.key")]
    [InlineData("""{"operation": "set", "key": "k"}""", "Config.value")]
    [InlineData("""{"operation": "set", "key": "k", "value": 1, "ttlSeconds": -1}""", "Config.ttlSeconds")]
    [InlineData("""{"operation": "get", "key": "k", "namespace": "Bad NS"}""", "Config.namespace")]
    [InlineData("""{"operation": "divide", "key": "k", "by": 0}""", "Config.by")]
    public void Validate_ShouldRejectBadConfig(string config, string path)
        => FluentActions.Invoking(() => WorkflowKvNodes.Validate(JsonNode.Parse(config).AsObject())).Should().Throw<FormatException>().WithMessage($"{path}*");

    [Fact]
    public void CreateRequest_ShouldEvaluateExpressions()
    {
        var request = WorkflowKvNodes.CreateRequest(new JsonObject
        {
            ["operation"] = "Set",
            ["key"] = "last-{{ input.id }}",
            ["value"] = "{{ steps.fetch.result.rows }}",
            ["ttlSeconds"] = 60,
        }, Context(), _now);

        request.Operation.Should().Be("set");
        request.Key.Should().Be("last-17");
        request.Value.GetValue<int>().Should().Be(3);
        request.TtlSeconds.Should().Be(60);

        WorkflowKvNodes.Read(WorkflowKvNodes.Serialize(request)).Should().BeEquivalentTo(request, o => o.Excluding(r => r.Value));
    }

    [Fact]
    public async Task Execute_ShouldSetIncrementGetAndDelete()
    {
        var store = new KvStore(new KvStoreTests.InMemoryKvRepository());
        var at = _now.UtcDateTime;

        var set = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "set", Key = "k", Value = JsonValue.Create(5) }, "workflow:w", at, default);

        set.Status.Should().Be(WorkflowStepStatus.Completed);
        JsonNode.Parse(set.Result)!["version"]!.GetValue<long>().Should().Be(1);

        var increment = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "increment", Key = "k", By = 2 }, "workflow:w", at, default);

        JsonNode.Parse(increment.Result)!["value"]!.GetValue<decimal>().Should().Be(7);

        var get = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "get", Key = "k" }, "workflow:w", at, default);
        var result = JsonNode.Parse(get.Result)!;

        result["exists"]!.GetValue<bool>().Should().BeTrue();
        result["value"]!.GetValue<decimal>().Should().Be(7);
        get.Port.Should().Be(WorkflowRunPlanner.SuccessPort);

        var delete = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "delete", Key = "k" }, "workflow:w", at, default);

        JsonNode.Parse(delete.Result)!["exists"]!.GetValue<bool>().Should().BeFalse();
    }

    [Fact]
    public async Task Execute_ShouldDecrementMultiplyAndDivide_AndFailADivisionByZero()
    {
        var store = new KvStore(new KvStoreTests.InMemoryKvRepository());
        var at = _now.UtcDateTime;

        async Task<WorkflowNodeOutcome> Run(string operation, decimal by)
            => await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = operation, Key = "k", By = by }, "workflow:w", at, default);

        JsonNode.Parse((await Run("increment", 10)).Result)!["value"]!.GetValue<decimal>().Should().Be(10);
        JsonNode.Parse((await Run("decrement", 4)).Result)!["value"]!.GetValue<decimal>().Should().Be(6);
        JsonNode.Parse((await Run("multiply", 3)).Result)!["value"]!.GetValue<decimal>().Should().Be(18);
        JsonNode.Parse((await Run("divide", 4)).Result)!["value"]!.GetValue<decimal>().Should().Be(4.5m);

        var byZero = await Run("divide", 0);

        byZero.Status.Should().Be(WorkflowStepStatus.Failed);
        byZero.Error.Should().Contain("divided by 0");
    }

    [Fact]
    public void Validate_ShouldAcceptAnExpressionAsTheAmountOfADivision()
        => FluentActions.Invoking(() => WorkflowKvNodes.Validate(JsonNode.Parse("""{"operation": "divide", "key": "k", "by": "{{ input.n }}"}""")!.AsObject())).Should().NotThrow();

    [Fact]
    public async Task Execute_GetOfAMissingKey_ShouldCompleteOrFailAsConfigured()
    {
        var store = new KvStore(new KvStoreTests.InMemoryKvRepository());

        var missing = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "get", Key = "none" }, null, _now.UtcDateTime, default);

        missing.Status.Should().Be(WorkflowStepStatus.Completed);
        JsonNode.Parse(missing.Result)!["exists"]!.GetValue<bool>().Should().BeFalse();

        var failing = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "get", Key = "none", FailIfMissing = true }, null, _now.UtcDateTime, default);

        failing.Status.Should().Be(WorkflowStepStatus.Failed);
        failing.Error.Should().Contain("none");
    }

    [Fact]
    public async Task Execute_VersionConflict_ShouldFailTheNode()
    {
        var store = new KvStore(new KvStoreTests.InMemoryKvRepository());

        await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "set", Key = "k", Value = JsonValue.Create(1) }, null, _now.UtcDateTime, default);

        var conflict = await WorkflowKvNodes.ExecuteAsync(store, 1, new WorkflowKvRequest { Operation = "set", Key = "k", Value = JsonValue.Create(2), ExpectedVersion = 0 }, null, _now.UtcDateTime, default);

        conflict.Status.Should().Be(WorkflowStepStatus.Failed);
    }

    [Theory]
    [InlineData("ttlSeconds", "1e20")]
    [InlineData("ttlSeconds", "-5")]
    [InlineData("expectedVersion", "1e20")]
    public void CreateRequest_ShouldRefuseANumberOutOfRange_ByItsName(string field, string value)
    {
        var config = new JsonObject { ["operation"] = "increment", ["key"] = "k", [field] = value };

        FluentActions.Invoking(() => WorkflowKvNodes.CreateRequest(config, Context(), _now)).Should().Throw<FormatException>().WithMessage($"Config.{field}*");
    }

    [Theory]
    [InlineData("42", "42")]
    [InlineData(" 12.5 ", "12.5")]
    [InlineData("true", "true")]
    [InlineData("""{"page": 2}""", """{"page":2}""")]
    [InlineData("[1, 2]", "[1,2]")]
    [InlineData("\"quoted\"", "\"quoted\"")]
    [InlineData("hello", "\"hello\"")]
    [InlineData("last-{{ input.id }}", "\"last-17\"")]
    [InlineData("{{ input.id }}", "17")]
    public void CreateRequest_Set_ShouldStoreTextThatIsJsonAsJson_AndOtherTextAsText(string value, string json)
    {
        var request = WorkflowKvNodes.CreateRequest(new JsonObject { ["operation"] = "set", ["key"] = "k", ["value"] = value }, Context(), _now);

        request.Value.ToJsonString().Should().Be(json);
    }

    [Fact]
    public void CreateRequest_Set_ShouldKeepAnExpressionThatReturnsTextAsText()
    {
        var request = WorkflowKvNodes.CreateRequest(new JsonObject { ["operation"] = "set", ["key"] = "k", ["value"] = "{{ input.code }}" }, Context("""{"code": "42"}"""), _now);

        request.Value.ToJsonString().Should().Be("\"42\"");
    }

    #endregion
}
