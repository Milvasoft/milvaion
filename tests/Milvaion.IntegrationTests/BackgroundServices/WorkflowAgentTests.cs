using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Features.Workflows.Agents;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowEvents;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Services.Workflows;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Xunit.Abstractions;
using ModelCall = Milvaion.Ai.AiToolCall;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Agent nodes with the engine and the agent service, and a runner that does what its script says: every iteration is a
/// stored step run before the next one, a call that needs an approval waits for a decision through the API, and the
/// answer is the result of the node. The jobs and workflows of agents are started by the engine.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowAgentTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    /// <summary>
    /// Asks for a tool that needs an approval, waits, runs it once it is approved, then answers.
    /// </summary>
    private sealed class ScriptedRunner : IAgentRunner
    {
        public List<AgentRun> Runs { get; } = [];

        public async IAsyncEnumerable<AgentUpdate> RunAsync(AgentRun run, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Runs.Add(run);
            await Task.Yield();

            if (run.Iterations.Count == 0)
            {
                yield return new AgentUpdate(new AgentIteration { Index = 0, Kind = AgentIterationKind.Start, Status = AgentIterationStatus.Done, Tools = [new AgentTool("wipe", "Wipes.", "{}")] }, null);
                yield return new AgentUpdate(new AgentIteration { Index = 1, Kind = AgentIterationKind.Model, Status = AgentIterationStatus.Done, Model = "scripted", ToolCalls = [new ModelCall("c1", "wipe", "{}")], InputTokens = 10, OutputTokens = 5 }, null);
                yield return new AgentUpdate(new AgentIteration { Index = 2, Kind = AgentIterationKind.Tool, Status = AgentIterationStatus.AwaitingApproval, ToolName = "wipe", Arguments = "{}", Hash = AgentIteration.HashOf(run.StepRunId, 2, "wipe", "{}") }, null);
                yield return new AgentUpdate(null, new AgentOutcome { Status = AgentOutcomeStatus.Waiting, Approvals = [2] });
                yield break;
            }

            var decision = run.Decisions.FirstOrDefault(d => d.Index == 2);

            if (decision == null)
            {
                yield return new AgentUpdate(null, new AgentOutcome { Status = AgentOutcomeStatus.Waiting, Approvals = [2] });
                yield break;
            }

            yield return new AgentUpdate(run.Iterations[2] with { Status = AgentIterationStatus.Done, DecidedBy = decision.DecidedBy, Result = decision.Approve ? "wiped" : "refused" }, null);
            yield return new AgentUpdate(new AgentIteration { Index = 3, Kind = AgentIterationKind.Model, Status = AgentIterationStatus.Done, Model = "scripted", Text = $"done, input {run.Input}", InputTokens = 20, OutputTokens = 7 }, null);
            yield return new AgentUpdate(null, new AgentOutcome { Status = AgentOutcomeStatus.Completed, Text = "done" });
        }
    }

    [Fact]
    public async Task Agent_ShouldStoreEveryIteration_WaitForTheDecision_AndAnswer()
    {
        await InitializeAsync();

        var (workflow, agent, gate) = await SeedAgentWorkflowAsync();
        var runId = await TriggerAsync(workflow, new JsonObject { ["order"] = "o-1" });
        var runner = new ScriptedRunner();

        await using var engine = await StartEngineAsync(runner);

        // Waits for the decision, with what it did so far stored.
        var waiting = await WaitForStepRunAsync(runId, agent, s => s.Status == WorkflowStepStatus.Running && s.WakeAt == null && s.ClaimedBy == null && s.Input != null);
        JsonNode.Parse(waiting.Input)!["order"]!.GetValue<string>().Should().Be("o-1");

        var rows = await GetDbContext().WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == runId && s.StepId == agent && s.Iteration > 0).OrderBy(s => s.Iteration).ToListAsync();
        rows.Select(r => r.Iteration).Should().Equal(1, 2, 3);
        rows[2].Status.Should().Be(WorkflowStepStatus.Running, "the call waits");

        await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();

        var detail = JsonNode.Parse(await client.GetStringAsync($"/api/v1/workflows/runs/run?RunId={runId}"))!["data"]!["stepRuns"]!.AsArray();
        var shown = detail.Single(s => (Guid)s!["workflowStepId"]! == agent)!["agent"]!;
        shown["awaitingApproval"]!.AsArray().Select(i => (int)i!).Should().Equal(2);
        shown["iterations"]!.AsArray().Should().HaveCount(3);
        ((Guid)shown["stepRunId"]!).Should().Be(waiting.Id);

        async Task<bool> DecideAsync(int index) => (await (await client.PostAsJsonAsync("/api/v1/workflows/agents/decisions", new DecideAgentCallCommand { StepRunId = waiting.Id, Index = index, Approve = true })).Content.ReadFromJsonAsync<Response<bool>>())!.IsSuccess;

        (await DecideAsync(1)).Should().BeFalse("a model call does not wait for a decision");
        (await DecideAsync(2)).Should().BeTrue();
        (await DecideAsync(2)).Should().BeFalse("a call is decided once");

        var done = await WaitForStepRunAsync(runId, agent, s => s.Status == WorkflowStepStatus.Completed);
        done.Port.Should().Be("success");
        JsonNode.Parse(done.Output)!["text"]!.GetValue<string>().Should().Be("done");

        // steps.agent.result.text == 'done'
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");

        rows = await GetDbContext().WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == runId && s.StepId == agent && s.Iteration > 0).OrderBy(s => s.Iteration).ToListAsync();
        rows.Select(r => r.Iteration).Should().Equal(1, 2, 3, 4);
        rows[2].Output.Should().Contain("wiped");
        runner.Runs.Last().Decisions.Should().ContainSingle(d => d.Index == 2 && d.Approve);
        runner.Runs.Last().Iterations.Should().HaveCount(3, "it went on from what was stored");
    }

    [Fact]
    public async Task AgentWork_ShouldStartAWorkflowOnce_AndGiveItsResults()
    {
        await InitializeAsync();

        var (parent, agent, _) = await SeedAgentWorkflowAsync();
        var parentRunId = await TriggerAsync(parent, new JsonObject { ["order"] = "o-2" });
        var tool = await SeedToolWorkflowAsync();
        var work = new WorkflowAgentWork(_serviceProvider.GetRequiredService<IServiceScopeFactory>());

        (await work.DescribeAsync(AgentToolKind.Workflow, tool.Id, tool.ProjectId)).Description.Should().Be("Waits for a go.");
        (await work.DescribeAsync(AgentToolKind.Workflow, tool.Id, tool.ProjectId + 1000)).Should().BeNull("another project");

        var key = Guid.CreateVersion7();
        var request = new AgentWorkRequest
        {
            Key = key,
            Kind = AgentToolKind.Workflow,
            Id = tool.Id,
            Arguments = """{"id":"t-1"}""",
            Run = new AgentRun { ProjectId = tool.ProjectId, WorkflowRunId = parentRunId, WorkflowStepId = agent, StepRunId = Guid.CreateVersion7() },
        };

        (await work.StartAsync(request)).IsEnded.Should().BeFalse();
        (await work.StartAsync(request)).IsEnded.Should().BeFalse("the same call starts nothing again");
        (await GetDbContext().WorkflowRuns.AsNoTracking().CountAsync(r => r.WorkflowId == tool.Id)).Should().Be(1);

        var bad = await work.StartAsync(request with { Key = Guid.CreateVersion7(), Arguments = """{"other":1}""" });
        bad.IsEnded.Should().BeTrue();
        bad.IsError.Should().BeTrue();
        bad.Result.Should().Contain("do not fit");

        await using var engine = await StartEngineAsync(new ScriptedRunner());

        await WaitForConditionAsync(async () => await GetDbContext().WorkflowStepRuns.AnyAsync(s => s.RunId == key && s.EventName == "tool.go" && s.Status == WorkflowStepStatus.Running), timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));
        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "tool.go", Correlation = "t-1", Payload = new JsonObject { ["n"] = 4 } })).Data.Should().Be(1);

        AgentWorkState state = null;
        (await WaitForConditionAsync(async () => (state = await work.GetAsync(key, tool.ProjectId)).IsEnded, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250))).Should().BeTrue();

        state.IsError.Should().BeFalse();
        JsonNode.Parse(state.Result)!["go"]!["n"]!.GetValue<int>().Should().Be(4);

        var started = await GetDbContext().WorkflowRuns.AsNoTracking().SingleAsync(r => r.Id == key);
        started.ParentRunId.Should().Be(parentRunId);
        started.ParentStepId.Should().Be(agent);
    }

    [Fact]
    public async Task AgentJob_ThatEnds_ShouldWakeTheAgent()
    {
        await InitializeAsync();

        var (parent, agent, _) = await SeedAgentWorkflowAsync();
        var runId = await TriggerAsync(parent, new JsonObject { ["order"] = "o-3" });
        var job = await SeedScheduledJobAsync($"AgentJob_{Guid.CreateVersion7():N}");
        var work = new WorkflowAgentWork(_serviceProvider.GetRequiredService<IServiceScopeFactory>());

        (await work.DescribeAsync(AgentToolKind.Job, job.Id, job.ProjectId)).Should().NotBeNull();

        // The agent waits for its job.
        var head = new WorkflowStepRun { Id = Guid.CreateVersion7(), ProjectId = parent.ProjectId, RunId = runId, StepId = agent, StepKey = "agent", NodeType = WorkflowNodeType.Agent, Status = WorkflowStepStatus.Running, StartedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow };
        var db = GetDbContext();
        db.WorkflowStepRuns.Add(head);
        await db.SaveChangesAsync();

        var key = Guid.CreateVersion7();
        await work.StartAsync(new AgentWorkRequest { Key = key, Kind = AgentToolKind.Job, Id = job.Id, Arguments = """{"n":1}""", Run = new AgentRun { ProjectId = parent.ProjectId, WorkflowRunId = runId, WorkflowStepId = agent, StepRunId = head.Id } });

        var occurrence = await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.Id == key);
        occurrence.CorrelationId.Should().Be(runId, "the status tracker finds the agent by it");
        occurrence.WorkflowRunId.Should().BeNull("it is not a step of the run");

        (await GetDbContext().WorkflowStepRuns.AsNoTracking().SingleAsync(s => s.Id == head.Id)).WakeAt.Should().BeNull();

        await _serviceProvider.GetRequiredService<IWorkflowEngineSignal>().AgentWorkEndedAsync([occurrence.CorrelationId]);

        (await GetDbContext().WorkflowStepRuns.AsNoTracking().SingleAsync(s => s.Id == head.Id)).WakeAt.Should().NotBeNull();
    }

    [Fact]
    public async Task AgentJob_ShouldGetTheArgumentsMergedIntoItsData_WithoutChangingWhatTheJobSets()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"HttpJob_{Guid.CreateVersion7():N}");
        var db = GetDbContext();
        await db.ScheduledJobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.JobData, """{"url":"https://api.example.com/orders","method":"GET","query":{"limit":10}}"""));

        var publisher = new CapturingPublisher();
        var work = new WorkflowAgentWork(new PublisherScopeFactory(_serviceProvider.GetRequiredService<IServiceScopeFactory>(), publisher));
        var runId = Guid.CreateVersion7();

        AgentWorkRequest Call(string arguments, JsonObject inputSchema = null) => new()
        {
            Key = Guid.CreateVersion7(),
            Kind = AgentToolKind.Job,
            Id = job.Id,
            Arguments = arguments,
            Run = new AgentRun
            {
                ProjectId = job.ProjectId,
                WorkflowRunId = runId,
                StepRunId = Guid.CreateVersion7(),
                Config = new AgentStepConfig { Connection = "main", Instructions = "Go.", Tools = [new AgentToolConfig { Kind = AgentToolKind.Job, Name = "orders", Id = job.Id, InputSchema = inputSchema }] },
            },
        };

        // The model knows nothing of the job's data: the job keeps it.
        (await work.StartAsync(Call("{}"))).IsError.Should().BeFalse();
        JsonNode.Parse(publisher.Published[^1])!["url"]!.GetValue<string>().Should().Be("https://api.example.com/orders");

        // New fields are added.
        (await work.StartAsync(Call("""{"customer":"c-7"}"""))).IsError.Should().BeFalse();
        var added = JsonNode.Parse(publisher.Published[^1])!;
        added["customer"]!.GetValue<string>().Should().Be("c-7");
        added["url"]!.GetValue<string>().Should().Be("https://api.example.com/orders");

        // The model cannot redirect the job.
        var redirected = await work.StartAsync(Call("""{"url":"https://evil.example.com"}"""));
        redirected.IsError.Should().BeTrue();
        redirected.Result.Should().Contain("url");
        publisher.Published.Should().HaveCount(2, "a call that would change the job's address is not run");

        // Unless the tool's input schema names the field.
        var schema = JsonNode.Parse("""{"type":"object","properties":{"query":{"type":"object"}}}""").AsObject();
        (await work.StartAsync(Call("""{"query":{"status":"open"}}""", schema))).IsError.Should().BeFalse();
        var merged = JsonNode.Parse(publisher.Published[^1])!["query"]!;
        merged["status"]!.GetValue<string>().Should().Be("open");
        merged["limit"]!.GetValue<int>().Should().Be(10, "objects are merged like a step's input");
    }

    private sealed class CapturingPublisher : Milvaion.Application.Interfaces.Messaging.IJobPublisher
    {
        public List<string> Published { get; } = [];

        public Task<bool> PublishJobAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
        {
            Published.Add(job.JobData);
            return Task.FromResult(true);
        }

        public Task<int> PublishBatchAsync(Dictionary<ScheduledJob, Guid> jobsWithOccurrence, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<uint> GetQueueMessageCountAsync(string routingPattern, CancellationToken cancellationToken = default) => Task.FromResult(0u);
    }

    /// <summary>Scopes of the host, with the publisher of the test.</summary>
    private sealed class PublisherScopeFactory(IServiceScopeFactory inner, Milvaion.Application.Interfaces.Messaging.IJobPublisher publisher) : IServiceScopeFactory
    {
        public IServiceScope CreateScope() => new Scope(inner.CreateScope(), publisher);

        private sealed class Scope(IServiceScope scope, Milvaion.Application.Interfaces.Messaging.IJobPublisher publisher) : IServiceScope, IAsyncDisposable, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object GetService(Type serviceType) => serviceType == typeof(Milvaion.Application.Interfaces.Messaging.IJobPublisher) ? publisher : scope.ServiceProvider.GetService(serviceType);

            public void Dispose() => scope.Dispose();

            public ValueTask DisposeAsync() => scope is IAsyncDisposable d ? d.DisposeAsync() : ValueTask.CompletedTask;
        }
    }

    private async Task<Workflow> SeedToolWorkflowAsync()
    {
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Tool_{Guid.CreateVersion7():N}",
            Description = "Waits for a go.",
            IsActive = true,
            ExposeAsTool = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                InputSchema = JsonNode.Parse("""{"type":"object","required":["id"],"properties":{"id":{"type":"string"}}}""").AsObject(),
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "go", StepName = "Go", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "tool.go", ["correlation"] = "{{ input.id }}" } }],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    private async Task<(Workflow Workflow, Guid Agent, Guid Gate)> SeedAgentWorkflowAsync()
    {
        var agentId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Agent_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition
                    {
                        Id = agentId, Key = "agent", StepName = "Agent", NodeType = WorkflowNodeType.Agent,
                        Config = JsonNode.Parse("""{"connection":"main","instructions":"Clean up.","tools":[{"kind":"Mcp","name":"ops","url":"https://mcp.example.com","mcpTools":["wipe"]}],"approveTools":["ops__wipe"]}""").AsObject(),
                        Input = new JsonObject { ["order"] = "{{ input.order }}" },
                    },
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = JsonNode.Parse("""{"expression":"{{ steps.agent.result.text == 'done' }}"}""").AsObject() },
                ],
                Edges = [new WorkflowEdgeDefinition { SourceStepId = agentId, TargetStepId = gateId, SourcePort = "success" }]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return (workflow, agentId, gateId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "agent", Input = input });

        response.IsSuccess.Should().BeTrue(response.Messages?.FirstOrDefault()?.Message);

        return response.Data.Id;
    }

    private async Task<RunningEngine> StartEngineAsync(IAgentRunner runner)
    {
        var options = Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 });
        var engine = new WorkflowEngineService(_serviceProvider, options, _serviceProvider.GetRequiredService<ILoggerFactory>(), null);
        var agents = new WorkflowAgentService(_serviceProvider, options, _serviceProvider.GetRequiredService<ILoggerFactory>(), runner);

        await engine.StartAsync(CancellationToken.None);
        await agents.StartAsync(CancellationToken.None);

        return new RunningEngine(engine, agents);
    }

    private sealed class RunningEngine(WorkflowEngineService engine, WorkflowAgentService agents) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await agents.StopAsync(CancellationToken.None);
            await engine.StopAsync(CancellationToken.None);
            agents.Dispose();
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
