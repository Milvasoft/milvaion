using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Services.Approvals;
using Milvaion.Infrastructure.Services.Workflows;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Approval nodes with the real engine, the real role check and the approval links of the identity stream.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowApprovalTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private const string _url = "/api/v1/workflows/approvals";

    [Fact]
    public async Task Approver_ShouldSeeAndAnswerIt_WithTheForm_OthersShouldNot()
    {
        await InitializeAsync();

        var (workflow, approval, gate) = await SeedWorkflowAsync(allowLinkDecision: false, timeoutSeconds: 600);
        var runId = await TriggerAsync(workflow);

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Running && s.Input != null);
        waiting.Input.Should().Contain("Pay 12");

        await SeedUserWithPermissionsAsync("somebody");
        await SeedUserWithPermissionsAsync("approver");

        var somebody = await _factory.CreateClient().LoginAsync("somebody");
        var approver = await _factory.CreateClient().LoginAsync("approver");

        (await ListAsync(somebody)).Should().BeEmpty("somebody holds no approver role");
        (await RespondAsync(somebody, waiting.Id, true, new JsonObject { ["ref"] = "R1" })).Should().BeFalse();

        var inbox = await ListAsync(approver);
        inbox.Should().ContainSingle();
        ((string)inbox[0]!["title"]).Should().Be("Pay 12");
        ((Guid)inbox[0]!["approvalId"]).Should().Be(waiting.Id);

        (await RespondAsync(approver, waiting.Id, true, null)).Should().BeFalse("the form is required to approve");
        (await RespondAsync(approver, waiting.Id, true, new JsonObject { ["ref"] = "R1" })).Should().BeTrue();
        (await RespondAsync(approver, waiting.Id, false, null)).Should().BeFalse("it was answered");

        var answered = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Completed);
        answered.Port.Should().Be("approved");
        answered.Output.Should().Contain("R1").And.Contain("approver");

        // The condition reads the form: steps.approval.result.form.ref == 'R1'.
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");
        (await ListAsync(approver)).Should().BeEmpty();
    }

    [Fact]
    public async Task Link_InLinkMode_ShouldRejectItOnce_AndATimedOutOneShouldNotTakeAnAnswer()
    {
        await InitializeAsync();

        var (workflow, approval, _) = await SeedWorkflowAsync(allowLinkDecision: true, timeoutSeconds: 600);
        var runId = await TriggerAsync(workflow);
        var (lateWorkflow, lateApproval, _) = await SeedWorkflowAsync(allowLinkDecision: true, timeoutSeconds: 2);
        var lateRunId = await TriggerAsync(lateWorkflow);

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Running && s.Input != null);
        var links = ActivatorUtilities.CreateInstance<ApprovalLinkService>(_serviceProvider, Options.Create(new AlertingOptions { MilvaionAppUrl = "https://milvaion.example.com" }));

        string Token(Guid id) => links.CreateUrl(id, "Ops chat", "ops", DateTime.UtcNow.AddHours(1)).Split('#')[1];

        var token = Token(waiting.Id);

        (await links.ViewAsync(token)).Title.Should().Be("Pay 12");
        (await links.RespondAsLinkAsync(token, new ApprovalAnswer(false, "no", "10.0.0.1"))).Should().Be(ApprovalLinkOutcome.Accepted);
        (await links.RespondAsLinkAsync(token, new ApprovalAnswer(true, "yes", "10.0.0.1"))).Should().Be(ApprovalLinkOutcome.Unusable);

        var answered = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Completed);
        answered.Port.Should().Be("rejected");
        answered.Output.Should().Contain("\"respondedBy\":\"link\"").And.Contain("Ops chat");

        var timedOut = await WaitForStepRunAsync(lateRunId, lateApproval, s => s.Status == WorkflowStepStatus.Completed);
        timedOut.Port.Should().Be("timeout");
        (await links.RespondAsLinkAsync(Token(timedOut.Id), new ApprovalAnswer(true, "late", null))).Should().Be(ApprovalLinkOutcome.Unusable);
    }

    [Fact]
    public async Task Sent_ShouldBeShownOnTheRun_AndALinkAnswerShouldRecordTheAddress()
    {
        await InitializeAsync();

        var (workflow, approval, _) = await SeedWorkflowAsync(allowLinkDecision: true, timeoutSeconds: 600);
        var runId = await TriggerAsync(workflow);

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Running && s.Input != null);

        // Three channels: e-mail (its addresses may be shown), a webhook (its address is a secret) and one that fails.
        var registry = new FakeRegistry(new FakeChannel("Finance mail", ["pay@example.com", "lead@example.com"], true),
                                        new FakeChannel("Ops hook", [], true),
                                        new FakeChannel("Broken", ["x@example.com"], false));
        var links = new CapturingLinks(ActivatorUtilities.CreateInstance<ApprovalLinkService>(_serviceProvider, Options.Create(new AlertingOptions { MilvaionAppUrl = "https://milvaion.example.com" })));

        await using (var scope = _serviceProvider.CreateAsyncScope())
        {
            var notifier = ActivatorUtilities.CreateInstance<WorkflowApprovalNotifier>(scope.ServiceProvider, registry, (IApprovalLinkService)links);
            waiting.Input = waiting.Input.Replace("\"no-such-channel\"", "\"Finance mail\",\"Ops hook\",\"Broken\"");

            await notifier.NotifyAsync([waiting], CancellationToken.None);
        }

        links.Addresses.Should().Equal(("Finance mail", "pay@example.com, lead@example.com"), ("Ops hook", "Ops hook"), ("Broken", "x@example.com"));

        // The run detail shows the text and where it went, to anybody who may read the run.
        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await _factory.CreateClient().LoginAsync();
        var detail = JsonNode.Parse(await root.GetStringAsync($"/api/v1/workflows/runs/run?RunId={runId}"))!["data"]!["stepRuns"]!.AsArray();
        var shown = detail.Single(s => (Guid)s!["workflowStepId"]! == approval)!["approval"]!;

        ((string)shown["title"]).Should().Be("Pay 12");
        ((string)shown["message"]).Should().Be("Order o-1");
        shown["sentTo"]!.AsArray().Select(d => ((string)d!["channel"], (string)d["address"])).Should().Equal(("Finance mail", "pay@example.com, lead@example.com"), ("Ops hook", null));
        shown.AsObject().ContainsKey("form").Should().BeFalse();

        var token = links.Urls[0].Split('#')[1];
        // A link cannot fill in the form, so it rejects.
        (await links.RespondAsLinkAsync(token, new ApprovalAnswer(false, "no", "10.0.0.1"))).Should().Be(ApprovalLinkOutcome.Accepted);

        var answered = await WaitForStepRunAsync(runId, approval, s => s.Status == WorkflowStepStatus.Completed);
        var output = JsonNode.Parse(answered.Output)!;

        ((string)output["channel"]).Should().Be("Finance mail");
        ((string)output["address"]).Should().Be("pay@example.com, lead@example.com");
    }

    private sealed class FakeChannel(string name, IReadOnlyList<string> addresses, bool works) : INotificationChannel
    {
        public string Name => name;

        public IReadOnlyList<string> Addresses => addresses;

        public Task<ChannelResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
            => Task.FromResult(works ? ChannelResult.Successful(name) : ChannelResult.Failed(name, "down"));
    }

    private sealed class FakeRegistry(params FakeChannel[] channels) : INotificationChannelRegistry
    {
        public Task<IReadOnlyList<ResolvedNotificationChannel>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ResolvedNotificationChannel>>([]);

        public Task<INotificationChannel> FindAsync(string name, int? projectId, CancellationToken cancellationToken = default) => Task.FromResult<INotificationChannel>(channels.FirstOrDefault(c => c.Name == name));

        public Task<IReadOnlyList<INotificationChannel>> GetForAlertAsync(IReadOnlyCollection<string> names, int? projectId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<INotificationChannel>>([]);

        public Task InvalidateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class CapturingLinks(ApprovalLinkService inner) : IApprovalLinkService
    {
        public List<(string Channel, string Address)> Addresses { get; } = [];

        public List<string> Urls { get; } = [];

        public string CreateUrl(Guid approvalId, string channel, string address, DateTime expiresAt)
        {
            Addresses.Add((channel, address));
            var url = inner.CreateUrl(approvalId, channel, address, expiresAt);
            Urls.Add(url);
            return url;
        }

        public Task<ApprovalLinkView> ViewAsync(string token, CancellationToken cancellationToken = default) => inner.ViewAsync(token, cancellationToken);

        public Task<(ApprovalLinkOutcome Outcome, ApprovalLinkView View)> OpenAsync(string token, int userId, CancellationToken cancellationToken = default) => inner.OpenAsync(token, userId, cancellationToken);

        public Task<ApprovalLinkOutcome> RespondAsUserAsync(string token, int userId, string userName, ApprovalAnswer answer, CancellationToken cancellationToken = default) => inner.RespondAsUserAsync(token, userId, userName, answer, cancellationToken);

        public Task<ApprovalLinkOutcome> RespondAsLinkAsync(string token, ApprovalAnswer answer, CancellationToken cancellationToken = default) => inner.RespondAsLinkAsync(token, answer, cancellationToken);
    }

    private async Task<JsonArray> ListAsync(HttpClient client)
        => JsonNode.Parse(await (await client.PatchAsJsonAsync(_url, new { })).Content.ReadAsStringAsync())!["data"]?.AsArray() ?? [];

    private async Task<bool> RespondAsync(HttpClient client, Guid approvalId, bool approved, JsonObject form)
        => (bool)JsonNode.Parse(await (await client.PostAsJsonAsync($"{_url}/respond", new { approvalId, approved, comment = "ok", form })).Content.ReadAsStringAsync())!["isSuccess"]!;

    private async Task<(Workflow Workflow, Guid Approval, Guid Gate)> SeedWorkflowAsync(bool allowLinkDecision, int timeoutSeconds)
    {
        var job = await SeedScheduledJobAsync($"ApprovalJob_{Guid.CreateVersion7():N}");
        var approvalId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();
        var rejectedId = Guid.CreateVersion7();

        var config = new JsonObject
        {
            ["title"] = "Pay {{ input.amount }}",
            ["message"] = "Order {{ input.orderId }}",
            ["form"] = JsonNode.Parse("""{"type":"object","required":["ref"],"properties":{"ref":{"type":"string"}}}"""),
            ["approverRoles"] = new JsonArray("approverRole"),
            ["allowLinkDecision"] = allowLinkDecision,
            ["channels"] = new JsonArray("no-such-channel"),
            ["timeoutSeconds"] = timeoutSeconds,
        };

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Approval_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            FailureStrategy = WorkflowFailureStrategy.ContinueOnFailure,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition { Id = approvalId, Key = "approval", StepName = "Approval", NodeType = WorkflowNodeType.Approval, Config = config },
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = new JsonObject { ["expression"] = "{{ steps.approval.result.form.ref == 'R1' }}" } },
                    new WorkflowStepDefinition { Id = rejectedId, Key = "rejected", StepName = "Rejected", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                ],
                Edges =
                [
                    new WorkflowEdgeDefinition { SourceStepId = approvalId, TargetStepId = gateId, SourcePort = "approved" },
                    new WorkflowEdgeDefinition { SourceStepId = approvalId, TargetStepId = rejectedId, SourcePort = "rejected" },
                ]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return (workflow, approvalId, gateId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "approval", Input = new JsonObject { ["amount"] = 12, ["orderId"] = "o-1" } });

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
