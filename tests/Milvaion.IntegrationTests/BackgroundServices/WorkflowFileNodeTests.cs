using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// File data nodes run by the engine against the file store: rows written to a file are read back by the next step.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowFileNodeTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task WrittenFile_ShouldBeReadBackByTheNextStep()
    {
        await InitializeAsync();

        var writeId = Guid.CreateVersion7();
        var readId = Guid.CreateVersion7();

        var workflow = await SeedAsync(
        [
            new WorkflowStepDefinition
            {
                Id = writeId, Key = "write", StepName = "Write", NodeType = WorkflowNodeType.FileData,
                Config = JsonNode.Parse("""{"operation":"write","rows":"{{ input.orders }}","fileName":"orders-{{ input.day }}","format":"xlsx","sheet":"Orders"}""")!.AsObject(),
            },
            new WorkflowStepDefinition
            {
                Id = readId, Key = "read", StepName = "Read", NodeType = WorkflowNodeType.FileData,
                Config = JsonNode.Parse("""{"operation":"read","file":"{{ steps.write.result.ref }}"}""")!.AsObject(),
            },
        ], [new WorkflowEdgeDefinition { SourceStepId = writeId, TargetStepId = readId }]);

        var runId = await TriggerAsync(workflow, JsonNode.Parse("""{"day":"2026-12-11","orders":[{"id":"A-1","qty":2,"total":19.98},{"id":"B-7","qty":1,"total":5}]}""")!.AsObject());

        await using var engine = await StartEngineAsync();

        var run = await WaitForRunAsync(runId);
        var steps = await GetDbContext().WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == runId).ToListAsync();

        run.Status.Should().Be(WorkflowStatus.Completed, string.Join(" | ", steps.Select(s => $"{s.StepId}: {s.Status} {s.Error}")));

        var written = JsonNode.Parse(steps.Single(s => s.StepId == writeId).Output)!;

        written["name"]!.GetValue<string>().Should().Be("orders-2026-12-11.xlsx");
        written["ref"]!.GetValue<string>().Should().StartWith("milvaion://").And.EndWith("/orders-2026-12-11.xlsx");
        written["rowCount"]!.GetValue<int>().Should().Be(2);

        var read = JsonNode.Parse(steps.Single(s => s.StepId == readId).Output)!;

        read["format"]!.GetValue<string>().Should().Be("xlsx");
        read["sheet"]!.GetValue<string>().Should().Be("Orders");
        read["columns"]!.AsArray().Select(c => c!.GetValue<string>()).Should().Equal("id", "qty", "total");
        read["rows"]![1]!["id"]!.GetValue<string>().Should().Be("B-7");
        read["rows"]![0]!["total"]!.GetValue<decimal>().Should().Be(19.98m);

        // The file belongs to the run, so the run's files list it.
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync(f => f.WorkflowRunId == runId)).Should().Be(1);
    }

    [Fact]
    public async Task ReadOfAMissingFile_ShouldFailTheStepWithAReason()
    {
        await InitializeAsync();

        var readId = Guid.CreateVersion7();

        var workflow = await SeedAsync(
        [
            new WorkflowStepDefinition
            {
                Id = readId, Key = "read", StepName = "Read", NodeType = WorkflowNodeType.FileData,
                Config = JsonNode.Parse($$"""{"operation":"read","file":"milvaion://default/uploads/{{Guid.CreateVersion7()}}/gone.csv"}""")!.AsObject(),
            },
        ], []);

        var runId = await TriggerAsync(workflow, []);

        await using var engine = await StartEngineAsync();

        var run = await WaitForRunAsync(runId);
        var step = await GetDbContext().WorkflowStepRuns.AsNoTracking().SingleAsync(s => s.RunId == runId && s.StepId == readId);

        run.Status.Should().Be(WorkflowStatus.Failed);
        step.Status.Should().Be(WorkflowStepStatus.Failed);
        step.Error.Should().Contain("gone.csv").And.Contain("not found");
    }

    [Fact]
    public async Task ContentGivenAsText_ShouldBeReadWithoutAFile()
    {
        await InitializeAsync();

        var readId = Guid.CreateVersion7();

        var workflow = await SeedAsync(
        [
            new WorkflowStepDefinition
            {
                Id = readId, Key = "read", StepName = "Read", NodeType = WorkflowNodeType.FileData,
                Config = JsonNode.Parse("""{"operation":"read","file":"{{ input.body }}"}""")!.AsObject(),
            },
        ], []);

        var runId = await TriggerAsync(workflow, new JsonObject { ["body"] = "city;population\nİzmir;4400000\nKonya;2300000\n" });

        await using var engine = await StartEngineAsync();

        (await WaitForRunAsync(runId)).Status.Should().Be(WorkflowStatus.Completed);

        var read = JsonNode.Parse((await GetDbContext().WorkflowStepRuns.AsNoTracking().SingleAsync(s => s.RunId == runId && s.StepId == readId)).Output)!;

        read["file"].Should().BeNull();
        read["format"]!.GetValue<string>().Should().Be("csv");
        read["rows"]![0]!["city"]!.GetValue<string>().Should().Be("İzmir");
        read["rows"]![1]!["population"]!.GetValue<decimal>().Should().Be(2300000);
    }

    private async Task<Workflow> SeedAsync(List<WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges)
    {
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Files_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition { SchemaVersion = WorkflowDefinition.CurrentSchemaVersion, Steps = steps, Edges = edges },
        };

        var db = GetDbContext();

        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "files", Input = input });

        response.IsSuccess.Should().BeTrue(response.Messages?.FirstOrDefault()?.Message);

        return response.Data.Id;
    }

    private async Task<RunningEngine> StartEngineAsync()
    {
        var engine = new WorkflowEngineService(_serviceProvider,
                                               Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }),
                                               _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                               null);

        await engine.StartAsync(CancellationToken.None);

        return new RunningEngine(engine);
    }

    private sealed class RunningEngine(WorkflowEngineService engine) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    private async Task<WorkflowRun> WaitForRunAsync(Guid runId)
    {
        WorkflowRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            var run = await GetDbContext().WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);

            found = run is { Status: not (WorkflowStatus.Pending or WorkflowStatus.Running) } ? run : null;

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"run {runId} should finish");

        return found;
    }
}
