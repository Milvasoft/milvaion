using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowInputSchemaTests
{
    private const string _order = """
        {"type":"object","required":["id"],"additionalProperties":false,"properties":{
          "id":{"type":"integer","minimum":1},
          "name":{"type":["string","null"],"minLength":2,"maxLength":5,"pattern":"^[a-z]+$"},
          "price":{"type":"number","exclusiveMinimum":0,"maximum":10},
          "kind":{"enum":["a","b",null]},
          "version":{"const":2},
          "tags":{"type":"array","minItems":1,"maxItems":2,"uniqueItems":true,"items":{"type":"string"}},
          "extra":{"type":"object","additionalProperties":{"type":"boolean"},"maxProperties":1}
        }}
        """;

    [Theory]
    [InlineData("{\"id\":1}")]
    [InlineData("{\"id\":1.0,\"name\":\"abc\",\"price\":10,\"kind\":\"a\",\"version\":2,\"tags\":[\"x\",\"y\"],\"extra\":{\"any\":true}}")]
    [InlineData("{\"id\":1,\"name\":null,\"kind\":null}")]
    public void Validate_Matching_ShouldPass(string input) => Validate(_order, input).Should().BeEmpty();

    [Theory]
    [InlineData("[]", "input: It must be object")]
    [InlineData("{}", "input.id: It is required")]
    [InlineData(null, "input.id: It is required")]
    [InlineData("{\"id\":\"1\"}", "input.id: It must be integer")]
    [InlineData("{\"id\":1.5}", "input.id: It must be integer")]
    [InlineData("{\"id\":0}", "input.id: It is too small")]
    [InlineData("{\"id\":1,\"other\":1}", "input: The property 'other' is not allowed")]
    [InlineData("{\"id\":1,\"name\":\"a\"}", "input.name: It is shorter")]
    [InlineData("{\"id\":1,\"name\":\"abcdef\"}", "input.name: It is longer")]
    [InlineData("{\"id\":1,\"name\":\"AB\"}", "input.name: It does not match")]
    [InlineData("{\"id\":1,\"price\":0}", "input.price: It is too small")]
    [InlineData("{\"id\":1,\"price\":10.1}", "input.price: It is too large")]
    [InlineData("{\"id\":1,\"kind\":\"c\"}", "input.kind: It is not one")]
    [InlineData("{\"id\":1,\"version\":3}", "input.version: It is not the allowed value")]
    [InlineData("{\"id\":1,\"tags\":[]}", "input.tags: It has too few")]
    [InlineData("{\"id\":1,\"tags\":[\"x\",\"x\"]}", "input.tags: Its items are not unique")]
    [InlineData("{\"id\":1,\"tags\":[\"x\",1]}", "input.tags[1]: It must be string")]
    [InlineData("{\"id\":1,\"extra\":{\"a\":1}}", "input.extra.a: It must be boolean")]
    [InlineData("{\"id\":1,\"extra\":{\"a\":true,\"b\":true}}", "input.extra: It has too few or too many")]
    public void Validate_NotMatching_ShouldNameTheField(string input, string message)
        => Validate(_order, input).Should().ContainSingle().Which.Should().StartWith(message);

    [Fact]
    public void Validate_ShouldNotEchoValues()
        => Validate(_order, "{\"id\":\"private\",\"name\":\"PRIVATE-private\",\"kind\":\"private\"}").Should().NotBeEmpty().And.OnlyContain(e => !e.Contains("rivate"));

    [Fact]
    public void Validate_ShouldLimitTheNumberOfErrors()
        => Validate("{\"items\":{\"type\":\"string\"}}", $"[{string.Join(',', Enumerable.Repeat("1", 500))}]").Should().HaveCount(20);

    [Fact]
    public void Validate_WithoutASchema_ShouldOnlyLimitTheSize()
    {
        WorkflowInputSchema.Validate(null, null).Should().BeEmpty();
        WorkflowInputSchema.Validate(null, new JsonArray(1, "x")).Should().BeEmpty();
        WorkflowInputSchema.Validate(null, JsonValue.Create(new string('a', WorkflowInputSchema.MaxInputBytes))).Should().ContainSingle().Which.Should().Contain("KB");
    }

    [Fact]
    public void Validate_TextThatCannotBeStored_ShouldFail()
    {
        Validate("{}", "{\"a\":\"x\\u0000\"}").Should().ContainSingle().Which.Should().Contain("null character");
        Validate("{\"properties\":{\"a\":{\"type\":\"string\"}}}", "{\"a\":\"\\ud800\"}").Should().ContainSingle().Which.Should().Contain("Unicode");
    }

    [Fact]
    public void Pattern_ThatWouldBacktrack_ShouldBeFast()
        => Validate("{\"pattern\":\"^(a+)+$\"}", $"\"{new string('a', 5000)}!\"").Should().ContainSingle();

    [Theory]
    [InlineData(_order)]
    [InlineData("{}")]
    [InlineData("{\"$schema\":\"x\",\"title\":\"t\",\"description\":\"d\",\"default\":1,\"format\":\"date\"}")]
    public void CheckSchema_Valid_ShouldPass(string schema) => Check(schema).Should().BeEmpty();

    [Theory]
    [InlineData("{\"type\":\"text\"}", "InputSchema.type")]
    [InlineData("{\"type\":[]}", "InputSchema.type")]
    [InlineData("{\"oneOf\":[]}", "InputSchema.oneOf")]
    [InlineData("{\"$ref\":\"#/x\"}", "InputSchema.$ref")]
    [InlineData("{\"properties\":[]}", "InputSchema.properties")]
    [InlineData("{\"properties\":{\"a\":{\"type\":\"nope\"}}}", "InputSchema.properties.a.type")]
    [InlineData("{\"items\":5}", "InputSchema.items")]
    [InlineData("{\"additionalProperties\":\"no\"}", "InputSchema.additionalProperties")]
    [InlineData("{\"required\":[1]}", "InputSchema.required")]
    [InlineData("{\"enum\":[]}", "InputSchema.enum")]
    [InlineData("{\"pattern\":\"(\"}", "InputSchema.pattern")]
    [InlineData("{\"pattern\":\"(?=a)\"}", "InputSchema.pattern")]
    [InlineData("{\"minLength\":-1}", "InputSchema.minLength")]
    [InlineData("{\"maximum\":\"5\"}", "InputSchema.maximum")]
    [InlineData("{\"uniqueItems\":1}", "InputSchema.uniqueItems")]
    public void CheckSchema_Invalid_ShouldNameThePlace(string schema, string place)
        => Check(schema).Should().ContainSingle().Which.Should().StartWith($"{place}: ");

    [Fact]
    public void CheckSchema_NestedTooDeeply_ShouldFail()
        => Check(string.Concat(Enumerable.Repeat("{\"items\":", 40)) + "{}" + new string('}', 40)).Should().ContainSingle().Which.Should().Contain("nested too deeply");

    [Fact]
    public void CreateValidator_ShouldCheckTheSchemaAndTheInputOfTheSchedule()
    {
        Errors(new() { InputSchema = JsonNode.Parse("{\"type\":\"nope\"}").AsObject() }).Should().Contain(e => e.StartsWith("InputSchema.type"));
        Errors(new() { InputSchema = JsonNode.Parse(_order).AsObject(), CronExpression = "0 0 9 * * *" }).Should().Contain(e => e.StartsWith("ScheduleInput: input.id"));
        Errors(new() { InputSchema = JsonNode.Parse(_order).AsObject(), CronExpression = "0 0 9 * * *", ScheduleInput = new JsonObject { ["id"] = 1 } }).Should().NotContain(e => e.Contains("input"));
        Errors(new() { InputSchema = JsonNode.Parse(_order).AsObject() }).Should().NotContain(e => e.Contains("input"), "nothing starts it without input");

        static IEnumerable<string> Errors(CreateWorkflowCommand command) => new CreateWorkflowCommandValidator().Validate(command).Errors.Select(e => e.ErrorMessage);
    }

    private static List<string> Validate(string schema, string input) => WorkflowInputSchema.Validate(JsonNode.Parse(schema).AsObject(), input == null ? null : JsonNode.Parse(input));

    private static List<string> Check(string schema) => WorkflowInputSchema.CheckSchema(JsonNode.Parse(schema).AsObject());
}
