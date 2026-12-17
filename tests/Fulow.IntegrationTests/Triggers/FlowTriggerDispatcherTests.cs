using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Fulow.Application.Features.Workflows.WorkflowTriggers.Events;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.IntegrationTests.TestBase;
using Milvasoft.Fulow.Sdk.Domain;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Fulow.IntegrationTests.Triggers;

/// <summary>
/// Flow triggers: the end of a job or a workflow starts one run per trigger, in the trigger's own project.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class FlowTriggerDispatcherTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private async Task<(ScheduledJob Job, Workflow Target, WorkflowTrigger Trigger)> SeedJobWatcherAsync(Action<FlowTriggerConfig> config = null, Action<WorkflowTrigger> change = null, int? projectId = null)
    {
        var job = await SeedJobAsync(projectId);
        var target = await SeedWorkflowAsync(projectId);
        var flow = Flow("job", job.Id, "success", "failure");
        config?.Invoke(flow);

        return (job, target, await SeedTriggerAsync(target, WorkflowTriggerKind.Flow, flow, change));
    }

    #region Jobs

    [Fact]
    public async Task JobEnd_ShouldStartOneRun_WithTheEndAsItsInput()
    {
        await InitializeAsync();

        var (job, target, trigger) = await SeedJobWatcherAsync();
        var occurrence = await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Completed, result: """{"rows":3}""");

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        run.WorkflowId.Should().Be(target.Id);
        run.TriggerDepth.Should().Be(1);
        var input = System.Text.Json.Nodes.JsonNode.Parse(run.Input)!;
        ((string)input["state"]).Should().Be("success");
        ((int)input["result"]!["rows"]!).Should().Be(3);

        var stored = await ReloadAsync(trigger.Id);
        stored.FireCount.Should().Be(1);
        stored.LastError.Should().BeNull();
    }

    [Fact]
    public async Task JobEnd_ReportedTwice_OrByTwoDispatchers_ShouldStartOneRun()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync();
        var occurrence = await SeedEndedOccurrenceAsync(job);

        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None)));
        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id, occurrence.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await FiringCountAsync(trigger.Id)).Should().Be(1);
    }

    [Fact]
    public async Task JobEnd_ShouldStartARunForEveryOccurrenceThatEnded()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync();
        var first = await SeedEndedOccurrenceAsync(job);
        var second = await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Failed, exception: "boom");

        await NewDispatcher().OccurrencesEndedAsync([first.Id, second.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task JobEnd_ThatIsNotOneOfTheChosenStates_ShouldStartNothing()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(c => c.States = ["failure"]);

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Completed)).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job, JobOccurrenceStatus.Failed, exception: "x")).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
    }

    [Theory]
    [InlineData(JobOccurrenceStatus.Queued)]
    [InlineData(JobOccurrenceStatus.Running)]
    public async Task JobOccurrence_ThatHasNotEnded_ShouldStartNothing(JobOccurrenceStatus status)
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(c => c.States = []);

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job, status)).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task JobEnd_OfAnotherJob_ShouldStartNothing()
    {
        await InitializeAsync();

        var (_, _, trigger) = await SeedJobWatcherAsync();
        var other = await SeedJobAsync();

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(other)).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task JobEnd_WithATriggerThatIsOff_OrOnAnInactiveWorkflow_OrInAnArchivedProject_ShouldStartNothing()
    {
        await InitializeAsync();

        var (job, _, disabled) = await SeedJobWatcherAsync(change: t => t.IsEnabled = false);

        var inactiveTarget = await SeedWorkflowAsync(isActive: false);
        var onInactive = await SeedTriggerAsync(inactiveTarget, WorkflowTriggerKind.Flow, Flow("job", job.Id));

        var archived = await SeedProjectAsync(archived: true);
        var archivedTarget = await SeedWorkflowAsync(archived.Id);
        var inArchived = await SeedTriggerAsync(archivedTarget, WorkflowTriggerKind.Flow, Flow("job", job.Id));

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job)).Id], CancellationToken.None);

        foreach (var trigger in new[] { disabled, onInactive, inArchived })
            (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task JobEnd_InAnotherProject_ShouldNeverStartTheRunOfATriggerInThisOne()
    {
        await InitializeAsync();

        var projectA = await SeedProjectAsync();
        var projectB = await SeedProjectAsync();

        // The trigger of B names the job of A. The end belongs to A, so B never sees it.
        var jobOfA = await SeedJobAsync(projectA.Id);
        var targetOfB = await SeedWorkflowAsync(projectB.Id);
        var snooping = await SeedTriggerAsync(targetOfB, WorkflowTriggerKind.Flow, Flow("job", jobOfA.Id));

        var targetOfA = await SeedWorkflowAsync(projectA.Id);
        var legitimate = await SeedTriggerAsync(targetOfA, WorkflowTriggerKind.Flow, Flow("job", jobOfA.Id));

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(jobOfA)).Id], CancellationToken.None);

        (await RunsOfAsync(snooping.Id)).Should().BeEmpty();
        (await RunsOfAsync(legitimate.Id)).Should().HaveCount(1);
        (await GetDbContext().WorkflowRuns.Where(r => r.ProjectId == projectB.Id).CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task JobEnd_WhenTheDispatcherIsTurnedOff_ShouldStartNothing()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync();

        await NewDispatcher(o => o.Enabled = false).OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job)).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task NoOccurrences_ShouldBeNothingToDo()
    {
        await InitializeAsync();

        await NewDispatcher().Invoking(d => d.OccurrencesEndedAsync([], CancellationToken.None)).Should().NotThrowAsync();
        await NewDispatcher().Invoking(d => d.OccurrencesEndedAsync([Guid.NewGuid()], CancellationToken.None)).Should().NotThrowAsync("an occurrence that is gone is not an error");
    }

    #endregion

    #region Condition and input

    [Fact]
    public async Task Condition_ThatMatchesNothing_ShouldStartNoRun_AndNotEvaluateTheSameEndAgain()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(c => c.Condition = "{{ input.result.rows > 100 }}");
        var occurrence = await SeedEndedOccurrenceAsync(job, result: """{"rows":3}""");

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
        (await FiringCountAsync(trigger.Id)).Should().Be(1, "the end is remembered as filtered");

        (await GetDbContext().WorkflowTriggerFirings.SingleAsync(f => f.TriggerId == trigger.Id)).RunId.Should().BeNull();
    }

    [Fact]
    public async Task Condition_ThatThrows_ShouldKeepTheErrorOnTheTrigger_StartNoRun_AndBeTriedAgainNextTime()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(c => c.Condition = "{{ input.status }}");
        var occurrence = await SeedEndedOccurrenceAsync(job);

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("not true or false");
        (await FiringCountAsync(trigger.Id)).Should().Be(0, "a failed event is not used up");
    }

    [Fact]
    public async Task InputTemplate_ShouldBuildTheInputOfTheRun()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(c => c.InputTemplate = System.Text.Json.Nodes.JsonNode.Parse("""{"occurrence":"{{ input.occurrenceId }}","constant":7}""")!.AsObject());
        var occurrence = await SeedEndedOccurrenceAsync(job);

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        var run = (await RunsOfAsync(trigger.Id)).Single();
        var input = System.Text.Json.Nodes.JsonNode.Parse(run.Input)!.AsObject();
        ((string)input["occurrence"]).Should().Be(occurrence.Id.ToString());
        ((int)input["constant"]!).Should().Be(7);
        input.ContainsKey("state").Should().BeFalse();
    }

    #endregion

    #region Rate limit, depth, cycles, bad settings

    [Fact]
    public async Task RateLimit_ShouldStopRunsBeyondTheLimit_AndSayWhy()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync(change: t => t.RateLimitPerMinute = 1);
        var first = await SeedEndedOccurrenceAsync(job);
        var second = await SeedEndedOccurrenceAsync(job);

        await NewDispatcher().OccurrencesEndedAsync([first.Id, second.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().HaveCount(1);
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("as many as it may");
    }

    [Fact]
    public async Task RunOfAWorkflowThatTheMaximumDepthOfTriggersLedTo_ShouldStartNoMore()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync();
        var db = GetDbContext();

        // An occurrence of a run that five flow triggers led to.
        var chained = new WorkflowRun { Id = Guid.CreateVersion7(), ProjectId = job.ProjectId, WorkflowId = (await SeedWorkflowAsync()).Id, CorrelationId = Guid.NewGuid(), Status = WorkflowStatus.Running, TriggerDepth = 5 };
        db.WorkflowRuns.Add(chained);
        await db.SaveChangesAsync();

        var occurrence = await SeedEndedOccurrenceAsync(job);
        await GetDbContext().JobOccurrences.Where(o => o.Id == occurrence.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.WorkflowRunId, chained.Id));

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("at most 5 may follow each other");
    }

    [Fact]
    public async Task SettingsThatCannotBeRead_ShouldBeAnErrorOnThatTriggerOnly()
    {
        await InitializeAsync();

        var (job, _, good) = await SeedJobWatcherAsync();
        var otherTarget = await SeedWorkflowAsync();
        var broken = await SeedTriggerAsync(otherTarget, WorkflowTriggerKind.Flow, Flow("job", job.Id), t => t.Config = """{"sourceType":"job","sourceId":"nonsense"}""");

        await GetDbContext().WorkflowTriggers.Where(t => t.Id == broken.Id).ExecuteUpdateAsync(s => s.SetProperty(t => t.SourceId, job.Id));

        await NewDispatcher().OccurrencesEndedAsync([(await SeedEndedOccurrenceAsync(job)).Id], CancellationToken.None);

        (await ReloadAsync(broken.Id)).LastError.Should().Contain("The settings cannot be read");
        (await RunsOfAsync(broken.Id)).Should().BeEmpty();
        (await RunsOfAsync(good.Id)).Should().HaveCount(1, "the other trigger is not held up by it");
    }

    #endregion

    #region Workflows

    private async Task<WorkflowRun> SeedEndedRunAsync(Workflow workflow, WorkflowStatus status, string error = null, int triggerDepth = 0)
    {
        var run = new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            CorrelationId = Guid.NewGuid(),
            Status = status,
            Error = error,
            StartTime = DateTime.UtcNow.AddSeconds(-3),
            EndTime = DateTime.UtcNow,
            DurationMs = 3000,
            TriggerDepth = triggerDepth,
        };

        var db = GetDbContext();
        db.WorkflowRuns.Add(run);
        await db.SaveChangesAsync();

        return run;
    }

    private async Task<List<WorkflowRun>> SeedBodyRunsAsync(WorkflowRun parent, int count, WorkflowStatus status = WorkflowStatus.Completed)
    {
        var db = GetDbContext();
        var runs = Enumerable.Range(1, count).Select(i => new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = parent.ProjectId,
            WorkflowId = parent.WorkflowId,
            CorrelationId = Guid.NewGuid(),
            Status = status,
            StartTime = DateTime.UtcNow.AddSeconds(-2),
            EndTime = DateTime.UtcNow,
            DurationMs = 2000,
            ParentRunId = parent.Id,
            ParentStepId = Guid.NewGuid(),
            ParentIteration = i,
            TestDefinition = new Milvasoft.Fulow.Sdk.Domain.JsonModels.WorkflowDefinition { Steps = [] },
            Depth = parent.Depth + 1,
            TriggerDepth = parent.TriggerDepth,
        }).ToList();

        db.WorkflowRuns.AddRange(runs);
        await db.SaveChangesAsync();

        return runs;
    }

    [Fact]
    public async Task BodyRunsOfALoop_ShouldStartNothing_OnlyTheEndOfTheRunThatHoldsThem()
    {
        await InitializeAsync();

        var source = await SeedWorkflowAsync();
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Flow, Flow("workflow", source.Id, "success", "failure"));
        var parent = await SeedEndedRunAsync(source, WorkflowStatus.Completed);
        var bodies = await SeedBodyRunsAsync(parent, 4);
        var failedBody = (await SeedBodyRunsAsync(parent, 1, WorkflowStatus.Failed)).Single();

        // The engine reports the bodies as they end, then the parent.
        await NewDispatcher().RunsEndedAsync([.. bodies.Select(b => b.Id), failedBody.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty("a body run is part of its parent run, not an end of the workflow");

        await NewDispatcher().RunsEndedAsync([parent.Id, .. bodies.Select(b => b.Id)], CancellationToken.None);

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        ((string)System.Text.Json.Nodes.JsonNode.Parse(run.Input)!["runId"]).Should().Be(parent.Id.ToString());
        (await FiringCountAsync(trigger.Id)).Should().Be(1);
    }

    [Fact]
    public async Task RunOfACalledWorkflow_ShouldStillStartTheTriggersThatWatchIt()
    {
        await InitializeAsync();

        var caller = await SeedWorkflowAsync();
        var called = await SeedWorkflowAsync();
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Flow, Flow("workflow", called.Id, "success"));
        var parent = await SeedEndedRunAsync(caller, WorkflowStatus.Completed);
        var child = await SeedEndedRunAsync(called, WorkflowStatus.Completed);

        // A sub-workflow run is a run of another workflow (no definition of its own), so its end is a real end.
        await GetDbContext().WorkflowRuns.Where(r => r.Id == child.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.ParentRunId, parent.Id).SetProperty(r => r.ParentIteration, 0));

        await NewDispatcher().RunsEndedAsync([child.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task JobEnd_InABodyRun_ShouldCountTheTriggerDepthOfTheRunThatHoldsIt()
    {
        await InitializeAsync();

        var (job, _, trigger) = await SeedJobWatcherAsync();
        var parent = await SeedEndedRunAsync(await SeedWorkflowAsync(job.ProjectId), WorkflowStatus.Running, triggerDepth: 2);
        var body = (await SeedBodyRunsAsync(parent, 1, WorkflowStatus.Running)).Single();
        var occurrence = await SeedEndedOccurrenceAsync(job);
        await GetDbContext().JobOccurrences.Where(o => o.Id == occurrence.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.WorkflowRunId, body.Id));

        await NewDispatcher().OccurrencesEndedAsync([occurrence.Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Which.TriggerDepth.Should().Be(3);
    }

    [Fact]
    public async Task WorkflowEnd_ShouldStartARun_OnceEvenWhenReportedTwice()
    {
        await InitializeAsync();

        var source = await SeedWorkflowAsync();
        var target = await SeedWorkflowAsync();
        var trigger = await SeedTriggerAsync(target, WorkflowTriggerKind.Flow, Flow("workflow", source.Id, "success"));
        var ended = await SeedEndedRunAsync(source, WorkflowStatus.Completed);

        await NewDispatcher().RunsEndedAsync([ended.Id], CancellationToken.None);
        await NewDispatcher().RunsEndedAsync([ended.Id], CancellationToken.None);

        var run = (await RunsOfAsync(trigger.Id)).Should().ContainSingle().Subject;
        var input = System.Text.Json.Nodes.JsonNode.Parse(run.Input)!;
        ((string)input["source"]!["type"]).Should().Be("workflow");
        ((string)input["runId"]).Should().Be(ended.Id.ToString());
    }

    [Theory]
    [InlineData(WorkflowStatus.Pending)]
    [InlineData(WorkflowStatus.Running)]
    public async Task WorkflowRun_ThatHasNotEnded_ShouldStartNothing(WorkflowStatus status)
    {
        await InitializeAsync();

        var source = await SeedWorkflowAsync();
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Flow, Flow("workflow", source.Id));

        await NewDispatcher().RunsEndedAsync([(await SeedEndedRunAsync(source, status)).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task WorkflowThatWatchesItself_ShouldNotBeStartedByItsOwnEnd()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var trigger = await SeedTriggerAsync(workflow, WorkflowTriggerKind.Flow, Flow("workflow", workflow.Id));

        await NewDispatcher().RunsEndedAsync([(await SeedEndedRunAsync(workflow, WorkflowStatus.Failed, error: "x")).Id], CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty();
        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("does not start itself");
    }

    [Fact]
    public async Task TwoWorkflowsThatStartEachOther_ShouldStopAtTheMaximumDepth()
    {
        await InitializeAsync();

        var a = await SeedWorkflowAsync();
        var b = await SeedWorkflowAsync();
        var aStartsOnB = await SeedTriggerAsync(a, WorkflowTriggerKind.Flow, Flow("workflow", b.Id, "success"));
        var bStartsOnA = await SeedTriggerAsync(b, WorkflowTriggerKind.Flow, Flow("workflow", a.Id, "success"));
        var dispatcher = NewDispatcher(o => o.MaxFlowDepth = 3);

        var ended = await SeedEndedRunAsync(a, WorkflowStatus.Completed);

        // Each run the chain starts "ends" at once; the chain is followed until it is refused.
        for (var step = 0; step < 6; step++)
        {
            await dispatcher.RunsEndedAsync([ended.Id], CancellationToken.None);

            var next = await GetDbContext().WorkflowRuns.Where(r => (r.TriggerId == aStartsOnB.Id || r.TriggerId == bStartsOnA.Id) && r.Status == WorkflowStatus.Pending)
                                                        .OrderByDescending(r => r.TriggerDepth).FirstOrDefaultAsync();

            if (next == null)
                break;

            await GetDbContext().WorkflowRuns.Where(r => r.Id == next.Id).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Completed).SetProperty(r => r.EndTime, DateTime.UtcNow));
            ended = next;
        }

        var all = await GetDbContext().WorkflowRuns.Where(r => r.TriggerId == aStartsOnB.Id || r.TriggerId == bStartsOnA.Id).ToListAsync();

        all.Should().NotBeEmpty();
        all.Max(r => r.TriggerDepth).Should().Be(3, "no run is started deeper than the maximum");
        all.Count.Should().BeLessThanOrEqualTo(3);
    }

    #endregion
}
