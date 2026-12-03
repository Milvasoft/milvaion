using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Overlap policies and deadlines of workflow runs.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowOverlapAndDeadlineTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task Skip_ShouldRejectAManualTriggerAndCancelAScheduledRun()
    {
        await InitializeAsync();

        var workflow = await SeedAsync(w => w.OverlapPolicy = WorkflowOverlapPolicy.Skip);
        var first = await TriggerAsync(workflow, fromSchedule: true);
        var second = await TriggerAsync(workflow, fromSchedule: true);

        await RunEngineUntilAsync(async () => await StatusAsync(first) == WorkflowStatus.Running && await StatusAsync(second) == WorkflowStatus.Cancelled);

        var skipped = await GetDbContext().WorkflowRuns.AsNoTracking().Include(r => r.StepOccurrences).FirstAsync(r => r.Id == second);
        skipped.Error.Should().StartWith("Skipped");
        skipped.StepOccurrences.Should().OnlyContain(o => o.StepStatus == WorkflowStepStatus.Skipped);

        var manual = await Mediator.Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id });
        manual.IsSuccess.Should().BeFalse();
        manual.Messages.Should().ContainSingle().Which.Message.Should().Contain("overlap policy");
    }

    [Fact]
    public async Task Queue_ShouldStartTheNextRunWhenOneHasFinished()
    {
        await InitializeAsync();

        var workflow = await SeedAsync(w => w.OverlapPolicy = WorkflowOverlapPolicy.Queue);
        var first = await TriggerAsync(workflow);
        var second = await TriggerAsync(workflow);

        await RunEngineUntilAsync(async () => await StatusAsync(first) == WorkflowStatus.Running);
        (await StatusAsync(second)).Should().Be(WorkflowStatus.Pending);

        await GetDbContext().JobOccurrences.Where(o => o.WorkflowRunId == first)
                            .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Completed).SetProperty(o => o.StepStatus, (WorkflowStepStatus?)WorkflowStepStatus.Completed));

        await RunEngineUntilAsync(async () => await StatusAsync(first) == WorkflowStatus.Completed && await StatusAsync(second) == WorkflowStatus.Running);
    }

    [Fact]
    public async Task Deadline_ShouldBeMarkedOnceOnARunThatIsLate()
    {
        await InitializeAsync();

        var late = await TriggerAsync(await SeedAsync(w => w.DeadlineSeconds = 1));
        var inTime = await TriggerAsync(await SeedAsync(w => w.DeadlineSeconds = 3600));

        await RunEngineUntilAsync(async () => await AlertedAtAsync(late) != null);

        var alertedAt = await AlertedAtAsync(late);
        await RunEngineUntilAsync(async () => { await Task.Delay(2500); return true; });

        (await AlertedAtAsync(late)).Should().Be(alertedAt);
        (await AlertedAtAsync(inTime)).Should().BeNull();
    }

    private MediatR.IMediator Mediator => _serviceProvider.GetRequiredService<MediatR.IMediator>();

    private async Task<Workflow> SeedAsync(Action<Workflow> configure)
    {
        var job = await SeedScheduledJobAsync($"OverlapJob_{Guid.CreateVersion7():N}");

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Overlap_{Guid.CreateVersion7():N}",
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new() { Id = Guid.CreateVersion7(), Key = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = job.Id }],
            },
        };

        configure(workflow);

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        return workflow;
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, bool fromSchedule = false)
        => (await Mediator.Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, FromSchedule = fromSchedule })).Data.Id;

    private async Task<WorkflowStatus> StatusAsync(Guid runId) => (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == runId)).Status;

    private async Task<DateTime?> AlertedAtAsync(Guid runId) => (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == runId)).DeadlineAlertedAt;

    private async Task RunEngineUntilAsync(Func<Task<bool>> condition)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var engine = new WorkflowEngineService(_serviceProvider, Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }), _serviceProvider.GetRequiredService<ILoggerFactory>(), null);

        await engine.StartAsync(cts.Token);

        var met = await WaitForConditionAsync(condition, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(300), cancellationToken: cts.Token);

        await engine.StopAsync(CancellationToken.None);

        met.Should().BeTrue();
    }
}
