using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

[Trait("Category", "Unit")]
public class WorkflowForEachTests
{
    private static readonly DateTime _now = new(2026, 12, 3, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void CreateRequest_ShouldEvaluateTheInputForEveryItem()
    {
        var context = new WorkflowExpressionContext(Guid.CreateVersion7(), _now, _ => null, """{"orders":[{"id":"a","n":1},{"id":"b","n":2}],"region":"eu"}""");
        var config = new JsonObject { ["workflowId"] = Guid.CreateVersion7().ToString(), ["items"] = "{{ input.orders }}", ["concurrency"] = 3 };

        var request = WorkflowForEach.CreateRequest(config, new JsonObject { ["id"] = "{{ item.id }}", ["position"] = "{{ index }}", ["region"] = "{{ input.region }}" }, context, _now);

        request.Concurrency.Should().Be(3);
        request.Items.Select(i => i!.ToJsonString()).Should().Equal("""{"id":"a","position":0,"region":"eu"}""", """{"id":"b","position":1,"region":"eu"}""");
    }

    [Fact]
    public void CreateRequest_WithoutInput_ShouldGiveObjectsAsTheyAre_AndWrapOtherItems()
    {
        var context = new WorkflowExpressionContext(Guid.CreateVersion7(), _now, _ => null, """{"list":[{"id":1},7,"x"]}""");

        var request = WorkflowForEach.CreateRequest(new JsonObject { ["items"] = "{{ input.list }}" }, null, context, _now);

        request.Concurrency.Should().Be(WorkflowForEach.DefaultConcurrency);
        request.Items.Select(i => i!.ToJsonString()).Should().Equal("""{"id":1}""", """{"item":7}""", """{"item":"x"}""");
    }

    [Theory]
    [InlineData("""{"list":5}""", "does not give a list")]
    [InlineData("""{}""", "does not give a list")]
    public void CreateRequest_WithoutAList_ShouldFail(string input, string message)
    {
        var context = new WorkflowExpressionContext(Guid.CreateVersion7(), _now, _ => null, input);

        var create = () => WorkflowForEach.CreateRequest(new JsonObject { ["items"] = "{{ input.list }}" }, null, context, _now);

        create.Should().Throw<FormatException>().WithMessage($"Config.items: *{message}*");
    }

    [Fact]
    public void CreateRequest_WithTooManyItems_ShouldFail()
    {
        var list = new JsonArray([.. Enumerable.Range(0, WorkflowForEach.MaxItems + 1).Select(i => (JsonNode)i)]);
        var context = new WorkflowExpressionContext(Guid.CreateVersion7(), _now, _ => null, new JsonObject { ["list"] = list }.ToJsonString());

        var create = () => WorkflowForEach.CreateRequest(new JsonObject { ["items"] = "{{ input.list }}" }, null, context, _now);

        create.Should().Throw<FormatException>().WithMessage("*at most 1000*");
    }

    [Fact]
    public void GetNext_ShouldStartTheNextItems_UpToTheConcurrency()
    {
        var request = Request(5, concurrency: 2);

        WorkflowForEach.GetNext(request, []).Select(n => n.Iteration).Should().Equal(1, 2);
        WorkflowForEach.GetNext(request, [Item(1, WorkflowStepStatus.Running), Item(2, WorkflowStepStatus.Running)]).Should().BeEmpty();
        WorkflowForEach.GetNext(request, [Item(1, WorkflowStepStatus.Completed), Item(2, WorkflowStepStatus.Running)]).Select(n => n.Iteration).Should().Equal(3);
        WorkflowForEach.GetNext(request, [Item(1, WorkflowStepStatus.Completed), Item(2, WorkflowStepStatus.Failed), Item(3, WorkflowStepStatus.Completed), Item(4, WorkflowStepStatus.Running)])
                       .Select(n => n.Iteration).Should().Equal(5);
        WorkflowForEach.GetNext(request, [.. Enumerable.Range(1, 5).Select(i => Item(i, WorkflowStepStatus.Completed))]).Should().BeEmpty();
    }

    [Fact]
    public void Settle_ShouldWaitForEveryItem_ThenGiveTheResultsInOrder()
    {
        var request = Request(2, concurrency: 2);

        WorkflowForEach.Settle(request, [Item(2, WorkflowStepStatus.Completed, "{\"n\":2}")]).Should().BeNull();
        WorkflowForEach.Settle(request, [Item(2, WorkflowStepStatus.Completed, "{\"n\":2}"), Item(1, WorkflowStepStatus.Running)]).Should().BeNull();

        var done = WorkflowForEach.Settle(request, [Item(2, WorkflowStepStatus.Completed, "{\"n\":2}"), Item(1, WorkflowStepStatus.Completed, "{\"n\":1}")]);

        done.Status.Should().Be(WorkflowStepStatus.Completed);
        done.Port.Should().Be("done");
        done.Result.Should().Be("""[{"n":1},{"n":2}]""");
    }

    [Fact]
    public void Settle_WithAFailedItem_ShouldFail_WithTheOthersResults()
    {
        var failed = WorkflowForEach.Settle(Request(3, 3), [Item(1, WorkflowStepStatus.Completed, "{\"n\":1}"), Item(2, WorkflowStepStatus.Failed, error: "boom"), Item(3, WorkflowStepStatus.Failed, error: "bang")]);

        failed.Status.Should().Be(WorkflowStepStatus.Failed);
        failed.Port.Should().Be("error");
        failed.Error.Should().Be("2 of 3 items failed. Item 2: boom");
        failed.Result.Should().Be("""[{"n":1},null,null]""");
    }

    [Fact]
    public void Settle_WithoutItems_ShouldBeDone()
        => WorkflowForEach.Settle(Request(0, 1), []).Result.Should().Be("[]");

    [Fact]
    public void Request_ShouldSurviveStorage()
    {
        var request = Request(2, 4);

        var read = WorkflowForEach.Read(WorkflowForEach.Serialize(request));

        read.Concurrency.Should().Be(4);
        read.Items.Select(i => i!.ToJsonString()).Should().Equal("""{"i":0}""", """{"i":1}""");
        WorkflowForEach.Read("not json").Should().BeNull();
    }

    private static WorkflowForEachRequest Request(int items, int concurrency)
        => new() { Items = [.. Enumerable.Range(0, items).Select(i => (JsonNode)new JsonObject { ["i"] = i })], Concurrency = concurrency };

    private static WorkflowStepRun Item(int iteration, WorkflowStepStatus status, string output = null, string error = null)
        => new() { Iteration = iteration, Status = status, Output = output, Error = error, EndedAt = status is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed ? _now : null };
}
