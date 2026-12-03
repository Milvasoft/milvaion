using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowEvents;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// WaitForEvent nodes: an event with the right name and correlation moves the run on; without one the timeout does.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowWaitForEventTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task Event_WithTheRightCorrelation_ShouldMoveTheRunOn_AndBeReadable()
    {
        await InitializeAsync();

        var (workflow, wait, gate) = await SeedWorkflowAsync(timeoutSeconds: 600);
        var runId = await TriggerAsync(workflow, new JsonObject { ["orderId"] = "o-1" });

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, wait, s => s.Status == WorkflowStepStatus.Running && s.EventName == "order.paid");

        waiting.Correlation.Should().Be("o-1");
        waiting.WakeAt.Should().BeCloseTo(waiting.StartedAt.Value.AddSeconds(600), TimeSpan.FromSeconds(1));

        // Through the API: the controller, its permission and the validation.
        await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();

        async Task<int> SendAsync(string correlation, int amount)
        {
            var response = await client.PostAsJsonAsync("/api/v1/workflows/events", new SendWorkflowEventCommand { EventName = "order.paid", Correlation = correlation, Payload = new JsonObject { ["amount"] = amount } });

            return (await response.Content.ReadFromJsonAsync<Response<int>>())!.Data;
        }

        (await SendAsync("o-2", 50)).Should().Be(0, "another order");
        (await SendAsync("o-1", 50)).Should().Be(1);
        (await SendAsync("o-1", 50)).Should().Be(0, "an event is taken once");

        var received = await WaitForStepRunAsync(runId, wait, s => s.Status == WorkflowStepStatus.Completed);
        received.Port.Should().Be("received");
        received.Output.Should().Contain("50");

        // The condition reads the payload: steps.wait.result.amount > 10.
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");

        var detail = JsonNode.Parse(await client.GetStringAsync($"/api/v1/workflows/runs/run?RunId={runId}"))!["data"]!["stepRuns"]!.AsArray();
        var waitRun = detail.Single(s => (Guid)s!["workflowStepId"]! == wait)!;

        ((string)waitRun["port"]).Should().Be("received");
        ((string)waitRun["eventName"]).Should().Be("order.paid");
        ((string)waitRun["outputData"]).Should().Contain("50");
    }

    [Fact]
    public async Task NoEvent_ShouldTakeTheTimeoutPort()
    {
        await InitializeAsync();

        var (workflow, wait, gate) = await SeedWorkflowAsync(timeoutSeconds: 2);
        var runId = await TriggerAsync(workflow, new JsonObject { ["orderId"] = "o-9" });

        await using var engine = await StartEngineAsync();

        (await WaitForStepRunAsync(runId, wait, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("timeout");
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();

        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "order.paid", Correlation = "o-9" })).Data.Should().Be(0, "it timed out");
    }

    private async Task<(Workflow Workflow, Guid Wait, Guid Gate)> SeedWorkflowAsync(int timeoutSeconds)
    {
        var job = await SeedScheduledJobAsync($"WaitJob_{Guid.CreateVersion7():N}");
        var waitId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();
        var afterId = Guid.CreateVersion7();
        var lateId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Wait_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            FailureStrategy = WorkflowFailureStrategy.ContinueOnFailure,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition { Id = waitId, Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "order.paid", ["correlation"] = "{{ input.orderId }}", ["timeoutSeconds"] = timeoutSeconds } },
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = JsonNode.Parse("""{"expression":"{{ steps.wait.result.amount > 10 }}"}""").AsObject() },
                    new WorkflowStepDefinition { Id = afterId, Key = "after", StepName = "After", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                    new WorkflowStepDefinition { Id = lateId, Key = "late", StepName = "Late", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                ],
                Edges =
                [
                    new WorkflowEdgeDefinition { SourceStepId = waitId, TargetStepId = gateId, SourcePort = "received" },
                    new WorkflowEdgeDefinition { SourceStepId = gateId, TargetStepId = afterId, SourcePort = "true" },
                    new WorkflowEdgeDefinition { SourceStepId = waitId, TargetStepId = lateId, SourcePort = "timeout" },
                ]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return (workflow, waitId, gateId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "wait", Input = input });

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

    private async Task<WorkflowStepRun> WaitForStepRunAsync(Guid runId, Guid stepId, Func<WorkflowStepRun, bool> predicate)
    {
        WorkflowStepRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            var stepRun = await GetDbContext().WorkflowStepRuns.AsNoTracking().FirstOrDefaultAsync(s => s.RunId == runId && s.StepId == stepId && s.Iteration == 0);

            found = stepRun != null && predicate(stepRun) ? stepRun : null;

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"step {stepId} of run {runId} should get there");

        return found;
    }
}
