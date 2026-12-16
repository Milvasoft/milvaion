using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// The layout of a form trigger: steps, sections, columns, file fields, conditions, and the result a form shows.
/// </summary>
[Trait("Application Unit Tests", "Form layout unit tests.")]
public class FormLayoutTests
{
    private const string _layout = """
        {
          "layout": {
            "steps": [
              { "title": " Who ", "sections": [ { "columns": 2, "fields": [
                { "name": "kind" },
                { "name": "company", "span": 2, "showWhen": { "field": "kind", "op": "equals", "value": "business" } },
                { "name": "size", "showWhen": { "field": "company", "op": "Filled", "value": "x" } }
              ] } ] },
              { "sections": [ { "fields": [ { "name": "cv", "control": "FILE", "accept": ".pdf", "maxSizeMb": 5 } ] } ] }
            ]
          },
          "waitForResult": true,
          "resultPath": "summary.text"
        }
        """;

    [Fact]
    public void Layout_ShouldBeReadAndCleaned()
    {
        var page = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Form, JsonNode.Parse(_layout), out var errors);

        errors.Should().BeEmpty();
        page.Layout.Steps.Should().HaveCount(2);
        page.Layout.Steps[0].Title.Should().Be("Who");
        page.Layout.Find("size").ShowWhen.Op.Should().Be(FormCondition.Filled);
        page.Layout.Find("size").ShowWhen.Value.Should().BeNull();
        page.Layout.Find("cv").IsFile.Should().BeTrue();
        page.Layout.Find("cv").MaxFileBytes.Should().Be(5 * 1024 * 1024);
        page.WaitForResult.Should().BeTrue();
        page.ResultPath.Should().Be("summary.text");

        // Stored and read back the same.
        WorkflowTriggerPage.Read(page.ToJson()).Layout.AllFields().Select(f => f.Name).Should().Equal("kind", "company", "size", "cv");
    }

    [Fact]
    public void Layout_ShouldBeDroppedForAChat()
    {
        var chat = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Chat, JsonNode.Parse(_layout), out var errors);

        errors.Should().BeEmpty();
        chat.Layout.Should().BeNull();
        chat.WaitForResult.Should().BeNull();
        chat.ResultPath.Should().BeNull();
    }

    [Theory]
    [InlineData("""{"layout":{"steps":[{"sections":[{"columns":5,"fields":[]}]}]}}""", "columns")]
    [InlineData("""{"layout":{"steps":[{"sections":[]}]}}""", "needs a section")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a"},{"name":"a"}]}]}]}}""", "placed twice")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a","span":2}]}]}]}}""", "spans")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a","control":"slider"}]}]}]}}""", "control")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a","control":"file","maxSizeMb":500}]}]}]}}""", "MB")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a","showWhen":{"field":"b"}}]}]}]}}""", "another field")]
    [InlineData("""{"layout":{"steps":[{"sections":[{"fields":[{"name":"a"},{"name":"b","showWhen":{"field":"a","op":"between"}}]}]}]}}""", "one of")]
    [InlineData("""{"resultPath":"a..b"}""", "resultPath")]
    public void Layout_ShouldRefuseWrongSettings(string json, string expected)
    {
        WorkflowTriggerPage.Parse(WorkflowTriggerKind.Form, JsonNode.Parse(json), out var errors).Should().BeNull();

        errors.Should().Contain(e => e.Contains(expected));
    }

    [Fact]
    public void Answers_ShouldDropFieldsTheirConditionsHide()
    {
        var page = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Form, JsonNode.Parse(_layout), out _);
        var answers = new JsonObject { ["kind"] = "person", ["company"] = "Acme", ["cv"] = "milvaion://p/uploads/1/cv.pdf" };

        var (refs, error) = page.PrepareAnswers(answers);

        error.Should().BeNull();
        refs.Should().Equal("milvaion://p/uploads/1/cv.pdf");
        answers.ContainsKey("company").Should().BeFalse();
        answers.ContainsKey("size").Should().BeFalse();

        var business = new JsonObject { ["kind"] = "business", ["company"] = "Acme", ["size"] = 3 };

        page.PrepareAnswers(business).Error.Should().BeNull();
        business.Select(p => p.Key).Should().Equal("kind", "company", "size");
    }

    [Fact]
    public void Answers_ShouldRefuseAFileThatWasNotUploaded()
    {
        var page = WorkflowTriggerPage.Parse(WorkflowTriggerKind.Form, JsonNode.Parse(_layout), out _);

        var (refs, error) = page.PrepareAnswers(new JsonObject { ["cv"] = "https://example.com/cv.pdf" });

        refs.Should().BeNull();
        error.Should().Contain("cv");
    }

    [Theory]
    [InlineData("equals", "3", 3, true)]
    [InlineData("equals", "true", true, true)]
    [InlineData("notequals", "a", "a", false)]
    [InlineData("filled", null, false, true)]
    [InlineData("empty", null, "", true)]
    [InlineData("empty", null, null, true)]
    public void Condition_ShouldCompareAsText(string op, string value, object answer, bool expected)
    {
        var condition = new FormCondition { Field = "x", Op = op, Value = value == null ? null : JsonValue.Create(value) };
        var answers = new JsonObject { ["x"] = answer == null ? null : JsonValue.Create(answer) };

        condition.IsMet(answers).Should().Be(expected);
    }

    [Fact]
    public void Result_ShouldBeReadByPath()
    {
        var results = new JsonObject { ["summary"] = new JsonObject { ["text"] = "Done", ["score"] = 3 } };

        new WorkflowTriggerPage { ResultPath = "summary.text" }.ReadResult(results).GetValue<string>().Should().Be("Done");
        new WorkflowTriggerPage { ResultPath = "score" }.ReadResult(results).GetValue<int>().Should().Be(3);
        new WorkflowTriggerPage { ResultPath = "missing" }.ReadResult(results).Should().BeNull();
        new WorkflowTriggerPage().ReadResult(results)["summary"]["text"].GetValue<string>().Should().Be("Done");
    }

    [Theory]
    [InlineData(".pdf,image/*", "cv.PDF", "application/pdf", true)]
    [InlineData("image/*", "a.png", "image/png", true)]
    [InlineData("text/csv", "a.csv", "text/csv; charset=utf-8", true)]
    [InlineData(".pdf", "a.exe", "application/octet-stream", false)]
    [InlineData(null, "a.exe", "application/octet-stream", true)]
    public void Accept_ShouldMatchLikeTheBrowser(string accept, string name, string type, bool expected)
        => WorkflowTriggerPage.IsAccepted(accept, name, type).Should().Be(expected);
}
