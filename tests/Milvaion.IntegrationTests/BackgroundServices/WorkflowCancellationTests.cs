using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.CancelWorkflow;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowEvents;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.KeyValue;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Runs that are cancelled while nodes wait, runs started by a step that are cancelled on their own, correlations that come
/// out empty, and nodes that throw: each must end only what it concerns.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowCancellationTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private const string _approvalsUrl = "/api/v1/workflows/approvals";

    [Fact]
    public async Task CancelledRun_ShouldEndItsWaitingNodes_AndTakeNoEventOrAnswer()
    {
        await InitializeAsync();

        var (workflow, wait, approval) = await SeedWaitingWorkflowAsync();
        var runId = await TriggerAsync(workflow, new JsonObject { ["orderId"] = "c-1" });

        await using var engine = await StartEngineAsync();

        await WaitForStepRunAsync(runId, wait, s => s.Status == WorkflowStepStatus.Running && s.EventName == "order.cancel-test");
        var waitingApproval = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Running && s.Input != null);

        await SeedUserWithPermissionsAsync("approver");
        var approver = await _factory.CreateClient().LoginAsync("approver");

        (await ListApprovalsAsync(approver)).Should().Contain(a => (Guid)a!["approvalId"]! == waitingApproval.Id);

        var mediator = _serviceProvider.GetRequiredService<MediatR.IMediator>();
        (await mediator.Send(new CancelWorkflowCommand { WorkflowRunId = runId, Reason = "stop" })).IsSuccess.Should().BeTrue();

        var stepRuns = await GetDbContext().WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == runId && (s.StepId == wait || s.StepId == approval)).ToListAsync();
        stepRuns.Should().HaveCount(2).And.OnlyContain(s => s.Status == WorkflowStepStatus.Cancelled && s.WakeAt == null && s.EndedAt != null);

        (await mediator.Send(new SendWorkflowEventCommand { EventName = "order.cancel-test", Correlation = "c-1" })).Data.Should().Be(0, "the run was cancelled");
        (await ListApprovalsAsync(approver)).Should().NotContain(a => (Guid)a!["approvalId"]! == waitingApproval.Id);
        (await RespondAsync(approver, waitingApproval.Id)).Should().BeFalse();

        await Task.Delay(1500);
        (await GetDbContext().WorkflowStepRuns.AsNoTracking().CountAsync(s => s.RunId == runId && s.Status == WorkflowStepStatus.Running)).Should().Be(0, "the engine leaves the cancelled run alone");
    }

    [Fact]
    public async Task NodesStillRunning_OfARunThatEnded_ShouldTakeNoEventOrAnswer()
    {
        await InitializeAsync();

        var (workflow, wait, approval) = await SeedWaitingWorkflowAsync();
        var runId = await TriggerAsync(workflow, new JsonObject { ["orderId"] = "c-2" });

        WorkflowStepRun waitingApproval;

        await using (await StartEngineAsync())
        {
            await WaitForStepRunAsync(runId, wait, s => s.Status == WorkflowStepStatus.Running && s.EventName == "order.cancel-test");
            waitingApproval = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Running && s.Input != null);
        }

        // The run ended without its nodes, as runs cancelled before this was fixed did.
        await GetDbContext().WorkflowRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Cancelled));

        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "order.cancel-test", Correlation = "c-2" })).Data.Should().Be(0);

        await SeedUserWithPermissionsAsync("approver");
        var approver = await _factory.CreateClient().LoginAsync("approver");

        (await ListApprovalsAsync(approver)).Should().NotContain(a => (Guid)a!["approvalId"]! == waitingApproval.Id);
        (await RespondAsync(approver, waitingApproval.Id)).Should().BeFalse();

        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            (await scope.ServiceProvider.GetRequiredService<IApprovalRecordStore>().FindAsync(waitingApproval.Id, Guid.CreateVersion7())).IsPending.Should().BeFalse();

            var responder = scope.ServiceProvider.GetRequiredService<IWorkflowApprovalResponder>();
            (await responder.TryRespondAsync(new ApprovalDecision { ApprovalId = waitingApproval.Id, TokenId = Guid.CreateVersion7(), RespondedBy = ApprovalResponderKind.Link, Approved = true }, null)).Should().BeFalse();
        }

        (await GetDbContext().WorkflowStepRuns.AsNoTracking().CountAsync(s => s.RunId == runId && s.Status == WorkflowStepStatus.Completed && (s.StepId == wait || s.StepId == approval))).Should().Be(0);
    }

    [Fact]
    public async Task CancellingAChildRun_ShouldFailTheSubWorkflowStep_ThroughItsErrorPort()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var subId = Guid.CreateVersion7();
        var nextId = Guid.CreateVersion7();
        var handledId = Guid.CreateVersion7();

        var parent = await SeedAsync(
        [
            new WorkflowStepDefinition { Id = subId, Key = "sub", StepName = "Sub", NodeType = WorkflowNodeType.SubWorkflow, Config = new JsonObject { ["workflowId"] = child.Id.ToString() }, Input = new JsonObject { ["id"] = "{{ input.orderId }}" } },
            new WorkflowStepDefinition { Id = nextId, Key = "next", StepName = "Next", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
            new WorkflowStepDefinition { Id = handledId, Key = "handled", StepName = "Handled", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
        ],
        [
            new WorkflowEdgeDefinition { SourceStepId = subId, TargetStepId = nextId, SourcePort = "success" },
            new WorkflowEdgeDefinition { SourceStepId = subId, TargetStepId = handledId, SourcePort = "error" },
        ]);

        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "s-1" });

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, subId, s => s.Status == WorkflowStepStatus.Running && s.ChildRunId != null);
        await WaitForChildWaitAsync(waiting.ChildRunId.Value);

        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new CancelWorkflowCommand { WorkflowRunId = waiting.ChildRunId.Value, Reason = "not needed" })).IsSuccess.Should().BeTrue();

        var failed = await WaitForStepRunAsync(runId, subId, s => s.Status == WorkflowStepStatus.Failed);
        failed.Port.Should().Be("error");
        failed.Error.Should().Contain("The run ended Cancelled").And.Contain("not needed");
        failed.EndedAt.Should().NotBeNull();

        (await WaitForStepRunAsync(runId, handledId, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await WaitForStepRunAsync(runId, nextId, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();
        (await WaitForRunAsync(runId)).Status.Should().NotBe(WorkflowStatus.Failed, "the error port handles it");
    }

    [Fact]
    public async Task CancellingTheRunOfAForEachItem_ShouldFailThatItem_AndTheNodeAfterTheOthers()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var eachId = Guid.CreateVersion7();
        var handledId = Guid.CreateVersion7();

        var parent = await SeedAsync(
        [
            new WorkflowStepDefinition
            {
                Id = eachId, Key = "each", StepName = "Each", NodeType = WorkflowNodeType.ForEach,
                Config = new JsonObject { ["workflowId"] = child.Id.ToString(), ["items"] = "{{ input.orders }}", ["concurrency"] = 5 },
                Input = new JsonObject { ["id"] = "{{ item.id }}" },
            },
            new WorkflowStepDefinition { Id = handledId, Key = "handled", StepName = "Handled", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
        ],
        [new WorkflowEdgeDefinition { SourceStepId = eachId, TargetStepId = handledId, SourcePort = "error" }]);

        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = new JsonArray(new JsonObject { ["id"] = "fe-1" }, new JsonObject { ["id"] = "fe-2" }) });

        await using var engine = await StartEngineAsync();

        List<WorkflowRun> children = [];
        (await WaitForConditionAsync(async () => (children = await GetDbContext().WorkflowRuns.AsNoTracking().Where(r => r.ParentRunId == runId).ToListAsync()).Count == 2,
                                     timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250))).Should().BeTrue();

        foreach (var c in children)
            await WaitForChildWaitAsync(c.Id);

        var second = children.Single(c => c.ParentIteration == 2);
        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new CancelWorkflowCommand { WorkflowRunId = second.Id, Reason = "drop" })).IsSuccess.Should().BeTrue();

        var item = await GetDbContext().WorkflowStepRuns.AsNoTracking().SingleAsync(s => s.RunId == runId && s.StepId == eachId && s.Iteration == 2);
        item.Status.Should().Be(WorkflowStepStatus.Failed);
        item.Port.Should().Be("error");
        item.Error.Should().Contain("The run ended Cancelled");

        (await WaitForStepRunAsync(runId, eachId, s => s.Status == WorkflowStepStatus.Running)).Should().NotBeNull("the other item still runs");
        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "child.go", Correlation = "fe-1", Payload = new JsonObject { ["amount"] = 1 } })).Data.Should().Be(1);

        (await WaitForStepRunAsync(runId, eachId, s => s.Status == WorkflowStepStatus.Failed)).Port.Should().Be("error");
        (await WaitForStepRunAsync(runId, handledId, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await WaitForRunAsync(runId)).Status.Should().NotBe(WorkflowStatus.Failed, "the error port handles it");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task CorrelationThatComesOutEmpty_ShouldFailTheNode(string orderId)
    {
        await InitializeAsync();

        var waitId = Guid.CreateVersion7();

        var workflow = await SeedAsync(
        [
            new WorkflowStepDefinition { Id = waitId, Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "order.empty-correlation", ["correlation"] = "{{ input.orderId }}" } },
        ], []);

        var input = new JsonObject();

        if (orderId != null)
            input["orderId"] = orderId;

        var runId = await TriggerAsync(workflow, input);

        await using var engine = await StartEngineAsync();

        var failed = await WaitForStepRunAsync(runId, waitId, s => s.Status == WorkflowStepStatus.Failed);
        failed.Error.Should().Contain("The correlation is empty");
        failed.Correlation.Should().BeNull();

        (await WaitForRunAsync(runId)).Status.Should().Be(WorkflowStatus.Failed);
        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "order.empty-correlation", Correlation = "anything" })).Data.Should().Be(0);
    }

    [Fact]
    public async Task NodeThatThrows_ShouldFailThroughItsErrorPath_AndLeaveTheOtherRunsOfThePassAlone()
    {
        await InitializeAsync();

        var kvId = Guid.CreateVersion7();
        var afterId = Guid.CreateVersion7();
        var handledId = Guid.CreateVersion7();

        var throwing = await SeedAsync(
        [
            new WorkflowStepDefinition { Id = kvId, Key = "kv", StepName = "Kv", NodeType = WorkflowNodeType.KvStore, Config = new JsonObject { ["operation"] = "get", ["key"] = ThrowingKvStore.Key } },
            new WorkflowStepDefinition { Id = afterId, Key = "after", StepName = "After", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
            new WorkflowStepDefinition { Id = handledId, Key = "handled", StepName = "Handled", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
        ],
        [
            new WorkflowEdgeDefinition { SourceStepId = kvId, TargetStepId = afterId },
            new WorkflowEdgeDefinition { SourceStepId = kvId, TargetStepId = handledId, SourcePort = "error" },
        ]);

        var okId = Guid.CreateVersion7();

        var fine = await SeedAsync(
        [
            new WorkflowStepDefinition { Id = okId, Key = "ok", StepName = "Ok", NodeType = WorkflowNodeType.KvStore, Config = new JsonObject { ["operation"] = "get", ["key"] = "kv-fine" } },
        ], []);

        // Both are due in the same pass.
        var throwingRunId = await TriggerAsync(throwing, []);
        var fineRunId = await TriggerAsync(fine, []);

        var provider = new KvOverridingProvider(_serviceProvider);

        await using var engine = await StartEngineAsync(provider);

        var failed = await WaitForStepRunAsync(throwingRunId, kvId, s => s.Status == WorkflowStepStatus.Failed);
        failed.Error.Should().Contain("Step 'Kv' failed").And.Contain("store broke");

        (await WaitForStepRunAsync(throwingRunId, handledId, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await WaitForStepRunAsync(throwingRunId, afterId, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();
        (await WaitForRunAsync(throwingRunId)).Status.Should().NotBe(WorkflowStatus.Failed, "the error port handles it");
        (await WaitForRunAsync(fineRunId)).Status.Should().Be(WorkflowStatus.Completed);
        (await WaitForStepRunAsync(fineRunId, okId, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
    }

    [Fact]
    public async Task DelayCutShortByTheRunTimeout_ShouldKeepWhenItStartedAndEnded()
    {
        await InitializeAsync();

        var delayId = Guid.CreateVersion7();

        var workflow = await SeedAsync([new WorkflowStepDefinition { Id = delayId, Key = "delay", StepName = "Delay", NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = 600 } }], [], timeoutSeconds: 2);
        var runId = await TriggerAsync(workflow, []);

        await using var engine = await StartEngineAsync();

        var delayed = await WaitForStepRunAsync(runId, delayId, s => s.Status == WorkflowStepStatus.Delayed);
        delayed.StartedAt.Should().NotBeNull();

        (await WaitForRunAsync(runId)).Status.Should().Be(WorkflowStatus.Cancelled);

        var cut = await WaitForStepRunAsync(runId, delayId, s => s.Status is WorkflowStepStatus.Cancelled or WorkflowStepStatus.Skipped);
        cut.StartedAt.Should().Be(delayed.StartedAt);
        cut.EndedAt.Should().NotBeNull();
        cut.WakeAt.Should().BeNull();
    }

    private async Task<(Workflow Workflow, Guid Wait, Guid Approval)> SeedWaitingWorkflowAsync()
    {
        var waitId = Guid.CreateVersion7();
        var approvalId = Guid.CreateVersion7();

        var workflow = await SeedAsync(
        [
            new WorkflowStepDefinition { Id = waitId, Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "order.cancel-test", ["correlation"] = "{{ input.orderId }}", ["timeoutSeconds"] = 600 } },
            new WorkflowStepDefinition
            {
                Id = approvalId, Key = "approval", StepName = "Approval", NodeType = WorkflowNodeType.Approval,
                Config = new JsonObject
                {
                    ["title"] = "Cancel test {{ input.orderId }}",
                    ["approverRoles"] = new JsonArray("approverRole"),
                    ["channels"] = new JsonArray("no-such-channel"),
                    ["timeoutSeconds"] = 600,
                },
            },
        ], []);

        return (workflow, waitId, approvalId);
    }

    private async Task<Workflow> SeedChildAsync()
        => await SeedAsync([new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "go", StepName = "Go", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "child.go", ["correlation"] = "{{ input.id }}" } }], []);

    private async Task<Workflow> SeedAsync(List<WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges, int timeoutSeconds = 3600)
    {
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Cancel_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = timeoutSeconds,
            Definition = new WorkflowDefinition { SchemaVersion = WorkflowDefinition.CurrentSchemaVersion, Steps = steps, Edges = edges }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "cancel", Input = input });

        response.IsSuccess.Should().BeTrue(response.Messages?.FirstOrDefault()?.Message);

        return response.Data.Id;
    }

    private async Task<JsonArray> ListApprovalsAsync(HttpClient client)
        => JsonNode.Parse(await (await client.PatchAsJsonAsync(_approvalsUrl, new { })).Content.ReadAsStringAsync())!["data"]?.AsArray() ?? [];

    private async Task<bool> RespondAsync(HttpClient client, Guid approvalId)
        => (bool)JsonNode.Parse(await (await client.PostAsJsonAsync($"{_approvalsUrl}/respond", new { approvalId, approved = false, comment = "late" })).Content.ReadAsStringAsync())!["isSuccess"]!;

    private async Task<RunningEngine> StartEngineAsync(IServiceProvider provider = null)
    {
        var engine = new WorkflowEngineService(provider ?? _serviceProvider,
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

    private async Task WaitForChildWaitAsync(Guid childRunId)
        => (await WaitForConditionAsync(async () => await GetDbContext().WorkflowStepRuns.AsNoTracking().AnyAsync(s => s.RunId == childRunId && s.Status == WorkflowStepStatus.Running && s.EventName == "child.go"),
                                        timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250))).Should().BeTrue($"run {childRunId} should wait for its event");

    private async Task<WorkflowRun> WaitForRunAsync(Guid runId)
    {
        WorkflowRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            found = await GetDbContext().WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId && r.Status != WorkflowStatus.Pending && r.Status != WorkflowStatus.Running);

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"run {runId} should end");

        return found;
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

    /// <summary>
    /// The KV store, except that reading <see cref="Key"/> throws what no node expects.
    /// </summary>
    private sealed class ThrowingKvStore(IKvStore inner) : IKvStore
    {
        public const string Key = "kv-throws";

        public Task<KvResult> GetAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default)
            => key == Key ? throw new InvalidCastException("The store broke.") : inner.GetAsync(projectId, ns, key, cancellationToken);

        public Task<KvResult> SetAsync(int projectId, KvWrite write, CancellationToken cancellationToken = default) => inner.SetAsync(projectId, write, cancellationToken);

        public Task<KvResult> IncrementAsync(int projectId, string ns, string key, decimal by, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default)
            => inner.IncrementAsync(projectId, ns, key, by, ttlSeconds, updatedBy, cancellationToken);

        public Task<KvResult> CalculateAsync(int projectId, string ns, string key, KvArithmetic operation, decimal operand, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default)
            => inner.CalculateAsync(projectId, ns, key, operation, operand, ttlSeconds, updatedBy, cancellationToken);

        public Task<KvResult> DeleteAsync(int projectId, string ns, string key, long? expectedVersion, CancellationToken cancellationToken = default)
            => inner.DeleteAsync(projectId, ns, key, expectedVersion, cancellationToken);
    }

    /// <summary>
    /// The services of the application, and of the scopes made from them, with <see cref="ThrowingKvStore"/> as the KV store.
    /// </summary>
    private sealed class KvOverridingProvider(IServiceProvider inner) : IServiceProvider, IServiceScopeFactory, IKeyedServiceProvider
    {
        public object GetService(Type serviceType)
        {
            if (serviceType == typeof(IServiceScopeFactory))
                return this;

            if (serviceType == typeof(IKvStore))
                return new ThrowingKvStore(inner.GetRequiredService<IKvStore>());

            return inner.GetService(serviceType);
        }

        public object GetKeyedService(Type serviceType, object serviceKey) => ((IKeyedServiceProvider)inner).GetKeyedService(serviceType, serviceKey);

        public object GetRequiredKeyedService(Type serviceType, object serviceKey) => ((IKeyedServiceProvider)inner).GetRequiredKeyedService(serviceType, serviceKey);

        public IServiceScope CreateScope() => new Scope(inner.GetRequiredService<IServiceScopeFactory>().CreateScope());

        private sealed class Scope(IServiceScope scope) : IServiceScope, IAsyncDisposable
        {
            public IServiceProvider ServiceProvider { get; } = new KvOverridingProvider(scope.ServiceProvider);

            public void Dispose() => scope.Dispose();

            public ValueTask DisposeAsync() => scope is IAsyncDisposable async ? async.DisposeAsync() : ValueTask.CompletedTask;
        }
    }
}
