using FluentAssertions;
using Milvaion.Application.Features.Workflows.PreviewExpression;
using Milvaion.Application.Workflows.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class ExpressionTemplateTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 2, 10, 30, 0, 125, TimeSpan.Zero);

    private const string _context = """
        {
          "input": {
            "name": "Ada", "empty": "", "nothing": null, "count": 3, "price": 1.50, "ok": true, "text": " a,b,c ",
            "first name": "Ada Byron", "tags": ["x", "y", "x"], "numbers": [3, 1, 2], "big": 1e400, "huge": 1e40, "tiny": -1e40, "broken": "\ud800",
            "items": [ {"id": 1, "price": 10, "tags": ["a"]}, {"id": 2, "price": 25.5, "tags": ["b", "c"]}, {"id": 3} ],
            "nested": { "Deep": { "Value": 7 } }, "secretText": "{{secret:stolen}}", "date": "2026-01-31T23:00:00+03:00"
          },
          "steps": {
            "fetch": { "result": { "rows": [1, 2] }, "status": "Completed", "error": null },
            "failed": { "result": null, "status": "Failed", "error": "boom" }
          },
          "run": { "id": "r1", "startedAt": "2026-12-02T09:00:00Z" }
        }
        """;

    #region Templates

    [Theory]
    [InlineData("plain text", "\"plain text\"")]
    [InlineData("", "\"\"")]
    [InlineData(null, "\"\"")]
    [InlineData("{{ input.count }}", "3")]
    [InlineData("{{input.ok}}", "true")]
    [InlineData("{{ input.nothing }}", "null")]
    [InlineData("{{ input.nested }}", "{\"Deep\":{\"Value\":7}}")]
    [InlineData(" {{ input.count }}", "\" 3\"")]
    [InlineData("{{ input.count }}{{ input.count }}", "\"33\"")]
    [InlineData("Hi {{ input.name }}, {{ input.nothing }}{{ input.ok }} {{ input.tags }}", "\"Hi Ada, true [\\u0022x\\u0022,\\u0022y\\u0022,\\u0022x\\u0022]\"")]
    [InlineData("{{ '}}' }}", "\"}}\"")]
    [InlineData("{{ '{{' }}", "\"{{\"")]
    [InlineData("a } b }} c { d", "\"a } b }} c { d\"")]
    public void Template_ShouldKeepTheTypeOfASingleExpression(string template, string expected) => ShouldBe(template, expected);

    [Theory]
    [InlineData("{{secret:db}}")]
    [InlineData("{{ secret:vault:apps/mail#password }}")]
    [InlineData("Bearer {{secret:token}}")]
    public void Secret_ShouldStayAsItIs(string template)
    {
        Evaluate(template).GetValue<string>().Should().Be(template);
        ExpressionTemplate.Parse(template).HasExpressions.Should().BeFalse();
    }

    [Fact]
    public void Secret_ShouldStayNextToAnExpression()
        => ShouldBe("{{ input.name }}:{{secret:db}}", "\"Ada:{{secret:db}}\"");

    [Theory]
    [InlineData("{{ input.secretText }}")]
    [InlineData("{{ split(input.secretText, ',') }}")]
    [InlineData("{{ '{' + '{secret:x}' + '}' }}")]
    [InlineData("{{{ '{secret:x' }}}}")]
    public void Secret_BroughtInByDataOrBuilt_ShouldFail(string template) => ShouldFail(template);

    [Fact]
    public void StepKeys_ShouldListTheReferredSteps()
        => ExpressionTemplate.Parse("{{ steps.fetch.result.rows[0] }} {{ map(input.items, steps[\"failed\"].status) }} {{ steps.fetch.error }}")
                             .StepKeys.Should().BeEquivalentTo("fetch", "failed");

    #endregion

    #region Paths

    [Theory]
    [InlineData("input[\"first name\"]", "\"Ada Byron\"")]
    [InlineData("input['name']", "\"Ada\"")]
    [InlineData("input.nested.deep.value", "7")]
    [InlineData("input.missing", "null")]
    [InlineData("input.missing.more[0]", "null")]
    [InlineData("input.tags[0]", "\"x\"")]
    [InlineData("input.tags[-2]", "\"y\"")]
    [InlineData("input.tags[9]", "null")]
    [InlineData("input.tags[-9]", "null")]
    [InlineData("input.items[*].id", "[1,2,3]")]
    [InlineData("input.items[*].price", "[10,25.5]")]
    [InlineData("input.items[*].tags[*]", "[\"a\",\"b\",\"c\"]")]
    [InlineData("input.items[*].tags[0]", "[\"a\",\"b\"]")]
    [InlineData("(input.items[*].id)[0]", "1")]
    [InlineData("input.nested[*].Value", "[7]")]
    [InlineData("input.missing[*].x", "[]")]
    [InlineData("input.items[?(item.price > 10)].id", "[2]")]
    [InlineData("input.items[?(index < 2)].id", "[1,2]")]
    [InlineData("input.items[*].tags[*][?(item != 'b')]", "[\"a\",\"c\"]")]
    [InlineData("first(input.items[?(item.id == 3)]).id", "3")]
    [InlineData("steps.fetch.result.rows[1]", "2")]
    [InlineData("steps[\"fetch\"].status", "\"Completed\"")]
    [InlineData("steps.failed.error", "\"boom\"")]
    [InlineData("steps.failed.result.any", "null")]
    [InlineData("run.id", "\"r1\"")]
    [InlineData("run.startedAt", "\"2026-12-02T09:00:00Z\"")]
    public void Path(string expression, string expected) => ShouldBe($"{{{{ {expression} }}}}", expected);

    [Theory]
    [InlineData("steps.unknown.result")]
    [InlineData("input.name.first")]
    [InlineData("input.count[0]")]
    [InlineData("input.name[*]")]
    [InlineData("item")]
    [InlineData("index")]
    public void Path_ThatCannotBeRead_ShouldFail(string expression) => ShouldFail($"{{{{ {expression} }}}}");

    [Fact]
    public void ForEach_ItemAndIndex_ShouldComeFromTheContext()
    {
        var context = JsonDocument.Parse("""{"item":{"a":1},"index":4}""").RootElement;

        ExpressionTemplate.Parse("{{ item.a }}-{{ index }}-{{ map(split('x,y', ','), index) }}").Evaluate(context).GetValue<string>().Should().Be("1-4-[0,1]");
    }

    [Fact]
    public void Context_Missing_ShouldReadAsNull()
        => ExpressionTemplate.Parse("{{ input.a ?? run.id ?? 'none' }}").Evaluate(default).GetValue<string>().Should().Be("none");

    #endregion

    #region Operators

    [Theory]
    [InlineData("1 + 2 * 3", "7")]
    [InlineData("(1 + 2) * 3", "9")]
    [InlineData("10 - 2 - 3", "5")]
    [InlineData("7 / 2", "3.5")]
    [InlineData("6 / 2", "3")]
    [InlineData("7 % 4", "3")]
    [InlineData("0.1 + 0.2", "0.3")]
    [InlineData("1.5 * 2", "3")]
    [InlineData("1e2 + 1", "101")]
    [InlineData("-input.count + 1", "-2")]
    [InlineData("--1", "1")]
    [InlineData("'a' + 1 + true + null", "\"a1true\"")]
    [InlineData("1 + 2 + 'a'", "\"3a\"")]
    [InlineData("1 == 1.0", "true")]
    [InlineData("'1' == 1", "false")]
    [InlineData("'a' == 'A'", "false")]
    [InlineData("null == input.missing", "true")]
    [InlineData("input.tags == split('x,y,x', ',')", "true")]
    [InlineData("input.nested == fromJson('{\"Deep\":{\"Value\":7.0}}')", "true")]
    [InlineData("input.nested != fromJson('{\"Deep\":{\"Value\":8}}')", "true")]
    [InlineData("input.big == input.big", "true")]
    [InlineData("input.huge > 5", "true")]
    [InlineData("input.huge < 5", "false")]
    [InlineData("5 < input.huge", "true")]
    [InlineData("input.tiny < input.count", "true")]
    [InlineData("input.huge >= input.tiny", "true")]
    [InlineData("input.big > input.huge", "true")]
    [InlineData("input.huge == 5", "false")]
    [InlineData("input.huge == input.huge", "true")]
    [InlineData("input.huge != input.tiny", "true")]
    [InlineData("'a' < 'b' && 2 >= 2 && 3 > 2 && 1 <= 1", "true")]
    [InlineData("input.missing > 1 || input.missing <= 1", "false")]
    [InlineData("true || false && false", "true")]
    [InlineData("!input.ok", "false")]
    [InlineData("!null", "true")]
    [InlineData("false && steps.unknown.result", "false")]
    [InlineData("true || steps.unknown.result", "true")]
    [InlineData("input.missing ?? input.nothing ?? 'x'", "\"x\"")]
    [InlineData("input.empty ?? 'x'", "\"\"")]
    [InlineData("input.ok ? 'yes' : steps.unknown.result", "\"yes\"")]
    [InlineData("input.count > 5 ? 'a' : input.count > 2 ? 'b' : 'c'", "\"b\"")]
    [InlineData("'it\\'s' + \" \\\"q\\\" \\u00e7\\n\"", "\"it's \\\"q\\\" ç\\n\"")]
    public void Operator(string expression, string expected) => ShouldBe($"{{{{ {expression} }}}}", expected);

    // The forms the condition rule builder writes (conditionRules.js).
    [Theory]
    [InlineData("contains(toString(input.count ?? ''), '3')", "true")]
    [InlineData("!contains(toString(input.price ?? ''), '9')", "true")]
    [InlineData("startsWith(toString(input.ok ?? ''), 'tr')", "true")]
    [InlineData("endsWith(toString(input.missing ?? ''), '1')", "false")]
    [InlineData("(toString(input.count) == '' || toString(input.count) == '[]' || toString(input.count) == '{}')", "false")]
    [InlineData("(toString(input.nothing) == '' || toString(input.nothing) == '[]' || toString(input.nothing) == '{}')", "true")]
    [InlineData("(toString(input.empty) == '' || toString(input.empty) == '[]' || toString(input.empty) == '{}')", "true")]
    [InlineData("(toString(input.tags) == '' || toString(input.tags) == '[]' || toString(input.tags) == '{}')", "false")]
    [InlineData("(toString(fromJson('[]')) == '' || toString(fromJson('[]')) == '[]' || toString(fromJson('[]')) == '{}')", "true")]
    [InlineData("(toString(fromJson('{}')) == '' || toString(fromJson('{}')) == '[]' || toString(fromJson('{}')) == '{}')", "true")]
    [InlineData("input.count != null", "true")]
    [InlineData("input.name > 'Ab'", "true")]
    public void RuleBuilderForm(string expression, string expected) => ShouldBe($"{{{{ {expression} }}}}", expected);

    [Theory]
    [InlineData("1 / 0")]
    [InlineData("1 % 0")]
    [InlineData("1 + null")]
    [InlineData("true + 1")]
    [InlineData("'a' - 1")]
    [InlineData("-'a'")]
    [InlineData("'a' < 1")]
    [InlineData("input.tags < input.tags")]
    [InlineData("!1")]
    [InlineData("'a' && true")]
    [InlineData("1 ? 2 : 3")]
    [InlineData("input.big + 1")]
    [InlineData("79228162514264337593543950335 + 1")]
    [InlineData("input.broken")]
    public void Operator_WithAWrongValue_ShouldFail(string expression) => ShouldFail($"{{{{ {expression} }}}}");

    #endregion

    #region Functions

    [Theory]
    [InlineData("length('abc')", "3")]
    [InlineData("length(input.tags)", "3")]
    [InlineData("length(input.nested)", "1")]
    [InlineData("length(null)", "0")]
    [InlineData("lower('ABC')", "\"abc\"")]
    [InlineData("upper('abc')", "\"ABC\"")]
    [InlineData("trim(input.text)", "\"a,b,c\"")]
    [InlineData("replace('a-b-c', '-', '+')", "\"a+b+c\"")]
    [InlineData("split('a,b', ',')", "[\"a\",\"b\"]")]
    [InlineData("join(input.numbers, '-')", "\"3-1-2\"")]
    [InlineData("join(split('', ','), '-')", "\"\"")]
    [InlineData("contains('abc', 'b')", "true")]
    [InlineData("contains(input.tags, 'y')", "true")]
    [InlineData("contains(input.numbers, 9)", "false")]
    [InlineData("startsWith('abc', 'ab') && endsWith('abc', 'bc')", "true")]
    [InlineData("substring('abcdef', 2)", "\"cdef\"")]
    [InlineData("substring('abcdef', 1, 2)", "\"bc\"")]
    [InlineData("substring('abc', 9, 2)", "\"\"")]
    [InlineData("substring('abc', -5, 99)", "\"abc\"")]
    [InlineData("first(input.tags) + last(input.numbers)", "\"x2\"")]
    [InlineData("first(split('', ',')[?(false)])", "null")]
    [InlineData("first(null)", "null")]
    [InlineData("map(input.items, item.id * 2)", "[2,4,6]")]
    [InlineData("map(input.tags, index + item)", "[\"0x\",\"1y\",\"2x\"]")]
    [InlineData("map(input.items, length(filter(item.tags ?? split('', 'x')[?(false)], item != 'b')))", "[1,1,0]")]
    [InlineData("filter(input.items, item.price != null)[*].id", "[1,2]")]
    [InlineData("filter(input.numbers, item > 1)", "[3,2]")]
    [InlineData("sum(input.items[*].price)", "35.5")]
    [InlineData("sum(filter(input.numbers, false))", "0")]
    [InlineData("min(input.numbers) + max(input.numbers)", "4")]
    [InlineData("max(input.tags)", "\"y\"")]
    [InlineData("min(filter(input.numbers, false))", "null")]
    [InlineData("avg(input.numbers)", "2")]
    [InlineData("avg(filter(input.numbers, false))", "null")]
    [InlineData("sort(input.numbers)", "[1,2,3]")]
    [InlineData("sort(split('b,a,B', ','))", "[\"B\",\"a\",\"b\"]")]
    [InlineData("unique(input.tags)", "[\"x\",\"y\"]")]
    [InlineData("unique(fromJson('[1, 1.0, \"1\", {\"a\":1}, {\"a\":1}]'))", "[1,\"1\",{\"a\":1}]")]
    [InlineData("keys(input.items[0])", "[\"id\",\"price\",\"tags\"]")]
    [InlineData("values(input.nested.Deep)", "[7]")]
    [InlineData("toJson(input.nested)", "\"{\\\"Deep\\\":{\\\"Value\\\":7}}\"")]
    [InlineData("toJson('ç')", "\"\\\"ç\\\"\"")]
    [InlineData("fromJson('{\"a\":[1]}').a[0]", "1")]
    [InlineData("toNumber(' 12.5 ')", "12.5")]
    [InlineData("toNumber(3)", "3")]
    [InlineData("toString(input.price)", "\"1.50\"")]
    [InlineData("toString(null)", "\"\"")]
    [InlineData("default(input.empty, 'x') + default(input.missing, 'y') + default('z', 'q')", "\"xyz\"")]
    [InlineData("now()", "\"2026-12-02T10:30:00.125Z\"")]
    [InlineData("formatDate(now(), 'dd.MM.yyyy HH:mm')", "\"02.12.2026 10:30\"")]
    [InlineData("formatDate(input.date, 'yyyy-MM-dd HH')", "\"2026-01-31 20\"")]
    [InlineData("formatDate('2026-02-03', 'dddd')", "\"Tuesday\"")]
    [InlineData("addSeconds('2026-12-31T23:59:59Z', 1)", "\"2027-01-01T00:00:00.000Z\"")]
    [InlineData("addSeconds('2026-01-01', -0.5)", "\"2025-12-31T23:59:59.500Z\"")]
    [InlineData("base64('çay')", "\"w6dheQ==\"")]
    [InlineData("sha256('abc')", "\"ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\"")]
    public void Function(string expression, string expected) => ShouldBe($"{{{{ {expression} }}}}", expected);

    [Fact]
    public void Uuid_ShouldReturnAGuid() => Guid.TryParse(Evaluate("{{ uuid() }}").GetValue<string>(), out _).Should().BeTrue();

    [Theory]
    [InlineData("length(1)")]
    [InlineData("lower(1)")]
    [InlineData("replace('a', '', 'b')")]
    [InlineData("split('a', '')")]
    [InlineData("join('a', ',')")]
    [InlineData("map('a', item)")]
    [InlineData("filter(input.numbers, item)")]
    [InlineData("first('abc')")]
    [InlineData("sum(input.tags)")]
    [InlineData("min(fromJson('[null]'))")]
    [InlineData("max(fromJson('[1, \"a\"]'))")]
    [InlineData("sort(input.items)")]
    [InlineData("sort(fromJson('[1, \"a\"]'))")]
    [InlineData("keys(input.tags)")]
    [InlineData("fromJson('{')")]
    [InlineData("toNumber('1,5')")]
    [InlineData("toNumber(true)")]
    [InlineData("formatDate('yesterday', 'yyyy')")]
    [InlineData("formatDate(now(), '%')")]
    [InlineData("addSeconds(now(), 1000000000000000)")]
    public void Function_WithAWrongValue_ShouldFail(string expression) => ShouldFail($"{{{{ {expression} }}}}");

    #endregion

    #region Syntax errors

    [Theory]
    [InlineData("{{", 2)]
    [InlineData("{{ }}", 2)]
    [InlineData("ab {{ input.name", 16)]
    [InlineData("{{ 'open }}", 3)]
    [InlineData("{{ '\\x' }}", 4)]
    [InlineData("{{ foo }}", 3)]
    [InlineData("{{ foo(1) }}", 3)]
    [InlineData("{{ lower() }}", 3)]
    [InlineData("{{ now(1) }}", 3)]
    [InlineData("{{ input. }}", 10)]
    [InlineData("{{ input[a] }}", 9)]
    [InlineData("{{ input[1.5] }}", 9)]
    [InlineData("{{ input[0 }}", 11)]
    [InlineData("{{ input[?true] }}", 10)]
    [InlineData("{{ 1 + }}", 7)]
    [InlineData("{{ 1 2 }}", 5)]
    [InlineData("{{ (1 }}", 6)]
    [InlineData("{{ 1 ? 2 }}", 9)]
    [InlineData("{{ a = 1 }}", 5)]
    [InlineData("{{ 1 & 2 }}", 5)]
    [InlineData("{{ steps }}", 9)]
    [InlineData("{{ steps.a }}", 11)]
    [InlineData("{{ steps.a.output }}", 10)]
    [InlineData("{{ run.name }}", 6)]
    [InlineData("{{ secret:a b }}", 3)]
    [InlineData("{{ 1e999 }}", 3)]
    public void Parse_ShouldReportThePosition(string template, int position)
    {
        var act = () => ExpressionTemplate.Parse(template);

        act.Should().Throw<ExpressionException>().Which.Position.Should().Be(position);
    }

    #endregion

    #region Limits

    [Theory]
    [InlineData("(", ")")]
    [InlineData("!", "")]
    [InlineData("-", "")]
    [InlineData("1 + ", "")]
    [InlineData("true ? 1 : ", "")]
    [InlineData("lower(", ")")]
    public void Parse_DeepNesting_ShouldFailInsteadOfOverflowingTheStack(string open, string close)
    {
        var act = () => ExpressionTemplate.Parse($"{{{{ {string.Concat(Enumerable.Repeat(open, 5000))}1{string.Concat(Enumerable.Repeat(close, 5000))} }}}}");

        act.Should().Throw<ExpressionException>();
    }

    [Fact]
    public void Parse_LongPath_ShouldFailInsteadOfOverflowingTheStack()
    {
        var act = () => ExpressionTemplate.Parse($"{{{{ input{string.Concat(Enumerable.Repeat(".a", 5000))} }}}}");

        act.Should().Throw<ExpressionException>();
    }

    [Fact]
    public void Parse_TooLong_ShouldFail()
    {
        var act = () => ExpressionTemplate.Parse(new string('a', ExpressionTemplate.MaxLength + 1));

        act.Should().Throw<ExpressionException>();
    }

    [Fact]
    public void Evaluate_TooManySteps_ShouldFail()
    {
        var context = JsonSerializer.SerializeToElement(new { input = Enumerable.Range(0, 200).ToArray() });

        ExpressionTemplate.Parse("{{ length(map(input, item + 1)) }}").Evaluate(context).GetValue<int>().Should().Be(200);

        var act = () => ExpressionTemplate.Parse("{{ map(input, map(input, 1)) }}").Evaluate(context);

        act.Should().Throw<ExpressionException>().WithMessage("*steps*");
    }

    [Fact]
    public void Evaluate_ResultOverOneMegabyte_ShouldFail()
    {
        var context = JsonSerializer.SerializeToElement(new { input = new string('a', 600_000) });

        ExpressionTemplate.Parse("{{ input }}").Evaluate(context).GetValue<string>().Should().HaveLength(600_000);

        foreach (var template in new[] { "{{ input + input }}", "{{ input }}{{ input }}", "{{ replace(input, 'a', 'bb') }}", "{{ map(split('a,b', ','), input) }}", "{{ toJson(map(split('a,b', ','), input)) }}" })
        {
            var act = () => ExpressionTemplate.Parse(template).Evaluate(context);

            act.Should().Throw<ExpressionException>().WithMessage("*1 MB*");
        }
    }

    [Fact]
    public void Evaluate_RepeatedWorkOnALargeText_ShouldBeLimited()
    {
        var context = JsonSerializer.SerializeToElement(new { input = new { text = new string('a', 600_000), items = Enumerable.Range(0, 500).ToArray() } });
        var act = () => ExpressionTemplate.Parse("{{ length(filter(input.items, contains(input.text, 'b'))) }}").Evaluate(context);

        act.Should().Throw<ExpressionException>().WithMessage("*steps*");
    }

    [Fact]
    public void Evaluate_DeepResult_ShouldFail()
    {
        var json = string.Concat(Enumerable.Repeat("[", 60)) + string.Concat(Enumerable.Repeat("]", 60));
        var act = () => ExpressionTemplate.Parse("{{ input }}").Evaluate(JsonDocument.Parse($$"""{"input":{{json}}}""").RootElement);

        act.Should().Throw<ExpressionException>().WithMessage("*nested too deeply*");
    }

    #endregion

    #region Preview

    [Theory]
    [InlineData("{{ 'a' }}", "string")]
    [InlineData("{{ 1 }}", "number")]
    [InlineData("{{ true }}", "boolean")]
    [InlineData("{{ input }}", "object")]
    [InlineData("{{ map(split('a', ','), 1) }}", "array")]
    [InlineData("{{ null }}", "null")]
    public async Task Preview_ShouldAnswerTheValueAndItsType(string template, string type)
    {
        var response = await new PreviewExpressionQueryHandler().Handle(new PreviewExpressionQuery { Template = template, Context = JsonDocument.Parse("""{"input":{}}""").RootElement }, default);

        response.Data.Type.Should().Be(type);
        response.Data.Error.Should().BeNull();
    }

    [Theory]
    [InlineData("{{ 1 + }}")]
    [InlineData("{{ 1 / 0 }}")]
    public async Task Preview_ShouldAnswerTheError(string template)
    {
        var response = await new PreviewExpressionQueryHandler().Handle(new PreviewExpressionQuery { Template = template }, default);

        response.IsSuccess.Should().BeTrue();
        response.Data.Error.Should().NotBeNullOrEmpty();
        response.Data.Type.Should().BeNull();
    }

    #endregion

    private static JsonNode Evaluate(string template) => ExpressionTemplate.Parse(template).Evaluate(JsonDocument.Parse(_context).RootElement, _now);

    private static void ShouldBe(string template, string expected)
    {
        var actual = Evaluate(template);

        Assert.True(JsonNode.DeepEquals(actual, JsonNode.Parse(expected)), $"{template} gave {actual?.ToJsonString() ?? "null"} instead of {expected}");
    }

    private static void ShouldFail(string template)
    {
        var act = () => Evaluate(template);

        act.Should().Throw<ExpressionException>();
    }
}
