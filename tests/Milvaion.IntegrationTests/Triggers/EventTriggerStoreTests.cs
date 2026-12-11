using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// The rows of event triggers: who may claim a trigger, the lease fence on its state, and the events it handled.
/// </summary>
/// <remarks>
/// Claims are made for the flow kind here: the host's own event trigger service never claims it, so it cannot take the
/// triggers a test is looking at.
/// </remarks>
[Collection(nameof(ServicesTestCollection))]
public class EventTriggerStoreTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private static readonly WorkflowTriggerKind[] _flow = [WorkflowTriggerKind.Flow];

    private async Task<WorkflowTrigger> SeedDueAsync(Workflow workflow, Action<WorkflowTrigger> change = null)
    {
        var source = await SeedJobAsync();

        return await SeedTriggerAsync(workflow, WorkflowTriggerKind.Flow, Flow("job", source.Id), t =>
        {
            t.NextCheckAt = Start.UtcDateTime.AddMinutes(-1);
            change?.Invoke(t);
        });
    }

    #region Claim

    [Fact]
    public async Task Claim_ShouldTakeDueEnabledTriggers_AndGiveThemALease()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var due = await SeedDueAsync(workflow);
        var store = NewStore();

        var claimed = await store.ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 10, CancellationToken.None);

        claimed.Select(t => t.Id).Should().Contain(due.Id);

        var stored = await ReloadAsync(due.Id);
        stored.LeasedBy.Should().Be("a");
        stored.LeaseExpiresAt.Should().Be(Start.UtcDateTime.AddSeconds(60));
    }

    [Fact]
    public async Task Claim_WithALimitOfZero_ShouldTakeNothing()
    {
        await InitializeAsync();

        var due = await SeedDueAsync(await SeedWorkflowAsync());

        (await NewStore().ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 0, CancellationToken.None)).Should().BeEmpty();
        (await ReloadAsync(due.Id)).LeasedBy.Should().BeNull();
    }

    [Fact]
    public async Task Claim_ShouldSkipDisabledTriggers_InactiveWorkflows_AndArchivedProjects()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var inactiveWorkflow = await SeedWorkflowAsync(isActive: false);
        var archived = await SeedProjectAsync(archived: true);
        var archivedWorkflow = await SeedWorkflowAsync(archived.Id);

        var disabled = await SeedDueAsync(workflow, t => t.IsEnabled = false);
        var onInactive = await SeedDueAsync(inactiveWorkflow);
        var inArchived = await SeedDueAsync(archivedWorkflow);
        var good = await SeedDueAsync(workflow);

        var claimed = await NewStore().ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 100, CancellationToken.None);

        claimed.Select(t => t.Id).Should().Contain(good.Id).And.NotContain([disabled.Id, onInactive.Id, inArchived.Id]);
    }

    [Fact]
    public async Task Claim_ShouldSkipTriggersThatAreNotDueYet_AndOfOtherKinds()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var later = await SeedDueAsync(workflow, t => t.NextCheckAt = Start.UtcDateTime.AddMinutes(5));
        var otherKind = await SeedDueAsync(workflow, t => t.Kind = WorkflowTriggerKind.Webhook);
        var exactlyNow = await SeedDueAsync(workflow, t => t.NextCheckAt = Start.UtcDateTime);
        var never = await SeedDueAsync(workflow, t => t.NextCheckAt = null);

        var claimed = await NewStore().ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 100, CancellationToken.None);

        claimed.Select(t => t.Id).Should().Contain([exactlyNow.Id, never.Id]).And.NotContain([later.Id, otherKind.Id]);
    }

    [Fact]
    public async Task Claim_ShouldNotTakeATriggerWhoseLeaseIsStillValid_ButTakeOneWhoseLeaseExpired()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var held = await SeedDueAsync(workflow, t => { t.LeasedBy = "other"; t.LeaseExpiresAt = Start.UtcDateTime.AddSeconds(30); });
        var expired = await SeedDueAsync(workflow, t => { t.LeasedBy = "other"; t.LeaseExpiresAt = Start.UtcDateTime.AddSeconds(-1); });

        var claimed = await NewStore().ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 100, CancellationToken.None);

        claimed.Select(t => t.Id).Should().Contain(expired.Id).And.NotContain(held.Id);
        (await ReloadAsync(held.Id)).LeasedBy.Should().Be("other");
        (await ReloadAsync(expired.Id)).LeasedBy.Should().Be("a");
    }

    [Fact]
    public async Task Claim_ByTwoInstancesAtOnce_ShouldGiveEveryTriggerToExactlyOne()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var ids = new List<Guid>();

        for (var i = 0; i < 24; i++)
            ids.Add((await SeedDueAsync(workflow)).Id);

        var a = NewStore();
        var b = NewStore();

        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => (i % 2 == 0 ? a : b).ClaimAsync(_flow, i % 2 == 0 ? "a" : "b", TimeSpan.FromSeconds(60), 8, CancellationToken.None)));

        var taken = results.SelectMany(r => r).Select(t => t.Id).Where(ids.Contains).ToList();

        taken.Should().OnlyHaveUniqueItems("a trigger is worked on by one instance");
        taken.Count.Should().Be(24, "every due trigger was taken by somebody");
    }

    [Fact]
    public async Task Claim_ShouldTakeTheOldestDueFirst_AndNeverCheckedBeforeThose()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var newer = await SeedDueAsync(workflow, t => t.NextCheckAt = Start.UtcDateTime.AddMinutes(-1));
        var older = await SeedDueAsync(workflow, t => t.NextCheckAt = Start.UtcDateTime.AddMinutes(-30));
        var never = await SeedDueAsync(workflow, t => t.NextCheckAt = null);

        var store = NewStore();
        var first = await store.ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 1, CancellationToken.None);

        first.Single().Id.Should().Be(never.Id);

        var second = await store.ClaimAsync(_flow, "a", TimeSpan.FromSeconds(60), 1, CancellationToken.None);

        second.Single().Id.Should().Be(older.Id);
        (await ReloadAsync(newer.Id)).LeasedBy.Should().BeNull();
    }

    #endregion

    #region Renew and release

    [Fact]
    public async Task Renew_ShouldExtendOnlyTheLeasesOfTheHolder_AndReturnWhatIsStillHeldAndOn()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var inactiveWorkflow = await SeedWorkflowAsync(isActive: false);
        var archivedWorkflow = await SeedWorkflowAsync((await SeedProjectAsync(archived: true)).Id);

        var mine = await SeedDueAsync(workflow, t => { t.LeasedBy = "a"; t.LeaseExpiresAt = Start.UtcDateTime.AddSeconds(5); });
        var taken = await SeedDueAsync(workflow, t => { t.LeasedBy = "b"; t.LeaseExpiresAt = Start.UtcDateTime.AddSeconds(5); });
        var disabled = await SeedDueAsync(workflow, t => { t.LeasedBy = "a"; t.IsEnabled = false; });
        var onInactive = await SeedDueAsync(inactiveWorkflow, t => t.LeasedBy = "a");
        var inArchived = await SeedDueAsync(archivedWorkflow, t => t.LeasedBy = "a");

        var held = await NewStore().RenewAsync([mine.Id, taken.Id, disabled.Id, onInactive.Id, inArchived.Id], "a", TimeSpan.FromSeconds(60), CancellationToken.None);

        held.Select(t => t.Id).Should().Equal(mine.Id);
        (await ReloadAsync(mine.Id)).LeaseExpiresAt.Should().Be(Start.UtcDateTime.AddSeconds(60));
        (await ReloadAsync(taken.Id)).LeaseExpiresAt.Should().Be(Start.UtcDateTime.AddSeconds(5), "it is not ours");
    }

    [Fact]
    public async Task Renew_WithNoTriggers_ShouldDoNothing()
    {
        await InitializeAsync();

        (await NewStore().RenewAsync([], "a", TimeSpan.FromSeconds(60), CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task Release_ShouldBeDoneOnlyByTheHolder_AndSetTheNextCheck()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var trigger = await SeedDueAsync(workflow, t => { t.LeasedBy = "a"; t.LeaseExpiresAt = Start.UtcDateTime.AddMinutes(1); });
        var store = NewStore();
        var next = Start.UtcDateTime.AddSeconds(45);

        await store.ReleaseAsync(trigger.Id, "intruder", next, CancellationToken.None);

        (await ReloadAsync(trigger.Id)).LeasedBy.Should().Be("a");

        await store.ReleaseAsync(trigger.Id, "a", next, CancellationToken.None);

        var stored = await ReloadAsync(trigger.Id);
        stored.LeasedBy.Should().BeNull();
        stored.LeaseExpiresAt.Should().BeNull();
        stored.NextCheckAt.Should().Be(next);
    }

    #endregion

    #region SaveState

    [Fact]
    public async Task SaveState_ByAnInstanceThatLostTheLease_ShouldWriteNothing()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => t.LeasedBy = "a");

        await NewStore().SaveStateAsync(trigger.Id, "b", new TriggerStateChange { Error = "late", SetWatermark = true, Watermark = "w" }, CancellationToken.None);

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Should().BeNull();
        stored.Watermark.Should().BeNull();
        stored.LastCheckedAt.Should().BeNull();
    }

    [Fact]
    public async Task SaveState_WithoutAnInstance_ShouldWriteWithoutTheFence_AsFlowTriggersDo()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => t.LeasedBy = "a");

        await NewStore().SaveStateAsync(trigger.Id, null, new TriggerStateChange { Error = "flow" }, CancellationToken.None);

        (await ReloadAsync(trigger.Id)).LastError.Should().Be("flow");
    }

    [Fact]
    public async Task SaveState_ShouldKeepTheErrorToItsColumn_AndRecordWhenItHappened()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => t.LeasedBy = "a");

        await NewStore().SaveStateAsync(trigger.Id, "a", new TriggerStateChange { Error = new string('e', EventTriggerStore.MaxErrorLength + 500) }, CancellationToken.None);

        var stored = await ReloadAsync(trigger.Id);
        stored.LastError.Length.Should().Be(EventTriggerStore.MaxErrorLength);
        stored.LastErrorAt.Should().Be(Start.UtcDateTime);
        stored.LastCheckedAt.Should().Be(Start.UtcDateTime);
    }

    [Fact]
    public async Task SaveState_WithoutAnError_ShouldClearTheLastError_UnlessAskedNotTo()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => { t.LeasedBy = "a"; t.LastError = "old"; });
        var store = NewStore();

        await store.SaveStateAsync(trigger.Id, "a", new TriggerStateChange { ClearError = false }, CancellationToken.None);

        var kept = await ReloadAsync(trigger.Id);
        kept.LastError.Should().Be("old");
        kept.LastCheckedAt.Should().Be(Start.UtcDateTime);

        await store.SaveStateAsync(trigger.Id, "a", new TriggerStateChange(), CancellationToken.None);

        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();
    }

    [Fact]
    public async Task SaveState_ThatChangesNothing_ShouldDoNothing()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => t.LeasedBy = "a");

        var act = () => NewStore().SaveStateAsync(trigger.Id, "a", new TriggerStateChange { Checked = false, ClearError = false }, CancellationToken.None);

        await act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task SaveState_ShouldWriteTheWatermarkAndTheRuntimeStateOnlyWhenAsked()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync(), t => { t.LeasedBy = "a"; t.Watermark = "w1"; t.RuntimeState = "{\"x\":1}"; });
        var store = NewStore();

        await store.SaveStateAsync(trigger.Id, "a", new TriggerStateChange { Watermark = "ignored", RuntimeState = "ignored" }, CancellationToken.None);

        var untouched = await ReloadAsync(trigger.Id);
        untouched.Watermark.Should().Be("w1");
        untouched.RuntimeState.Should().Contain("\"x\"");

        await store.SaveStateAsync(trigger.Id, "a", new TriggerStateChange { SetWatermark = true, Watermark = null, SetRuntimeState = true, RuntimeState = null }, CancellationToken.None);

        var cleared = await ReloadAsync(trigger.Id);
        cleared.Watermark.Should().BeNull();
        cleared.RuntimeState.Should().BeNull();
    }

    #endregion

    #region Events

    [Fact]
    public async Task TryAddEvent_ShouldAcceptAKeyOnce_AndMarkItSeenAgain()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();

        (await store.TryAddEventAsync(trigger.Id, "k", CancellationToken.None)).Should().BeTrue();

        Clock.Advance(TimeSpan.FromHours(1));

        (await store.TryAddEventAsync(trigger.Id, "k", CancellationToken.None)).Should().BeFalse();

        var firing = await GetDbContext().WorkflowTriggerFirings.SingleAsync(f => f.TriggerId == trigger.Id);
        firing.FiredAt.Should().Be(Start.UtcDateTime, "it fired once");
        firing.SeenAt.Should().Be(Start.UtcDateTime.AddHours(1), "but it was seen again");
    }

    [Fact]
    public async Task TryAddEvent_FromManyInstancesAtOnce_ShouldAcceptItForExactlyOne()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => NewStore().TryAddEventAsync(trigger.Id, "same-event", CancellationToken.None)));

        results.Count(r => r).Should().Be(1);
        (await FiringCountAsync(trigger.Id)).Should().Be(1);
    }

    [Fact]
    public async Task TryAddEvent_TheSameKeyOnTwoTriggers_ShouldBeTwoEvents()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var first = await SeedDueAsync(workflow);
        var second = await SeedDueAsync(workflow);
        var store = NewStore();

        (await store.TryAddEventAsync(first.Id, "k", CancellationToken.None)).Should().BeTrue();
        (await store.TryAddEventAsync(second.Id, "k", CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task Seen_ShouldGiveTheKnownKeys_AndMarkThemSeen()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();

        await store.TryAddEventAsync(trigger.Id, "a", CancellationToken.None);
        await store.TryAddEventAsync(trigger.Id, "b", CancellationToken.None);
        Clock.Advance(TimeSpan.FromMinutes(10));

        var seen = await store.SeenAsync(trigger.Id, ["a", "c"], CancellationToken.None);

        seen.Should().BeEquivalentTo(["a"]);

        var rows = await GetDbContext().WorkflowTriggerFirings.Where(f => f.TriggerId == trigger.Id).ToDictionaryAsync(f => f.Key, f => f.SeenAt);
        rows["a"].Should().Be(Start.UtcDateTime.AddMinutes(10));
        rows["b"].Should().Be(Start.UtcDateTime, "it was not in the list");
    }

    [Fact]
    public async Task Seen_WithNoKeys_ShouldGiveNothing_AndOnlyLookAtItsOwnTrigger()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var mine = await SeedDueAsync(workflow);
        var other = await SeedDueAsync(workflow);
        var store = NewStore();

        (await store.SeenAsync(mine.Id, [], CancellationToken.None)).Should().BeEmpty();

        await store.TryAddEventAsync(other.Id, "x", CancellationToken.None);

        (await store.SeenAsync(mine.Id, ["x"], CancellationToken.None)).Should().BeEmpty("the other trigger handled it");
    }

    [Fact]
    public async Task SetRun_ShouldCountTheRun_AndRecordWhenAndWhich()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();
        var runId = Guid.CreateVersion7();

        await store.TryAddEventAsync(trigger.Id, "k", CancellationToken.None);
        await store.SetRunAsync(trigger.Id, "k", runId, CancellationToken.None);

        var stored = await ReloadAsync(trigger.Id);
        stored.FireCount.Should().Be(1);
        stored.LastTriggeredAt.Should().Be(Start.UtcDateTime);
        (await GetDbContext().WorkflowTriggerFirings.SingleAsync(f => f.TriggerId == trigger.Id)).RunId.Should().Be(runId);
    }

    [Fact]
    public async Task RunsInLastMinute_ShouldCountOnlyEventsThatStartedARunRecently()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();

        await store.TryAddEventAsync(trigger.Id, "filtered", CancellationToken.None);
        await store.TryAddEventAsync(trigger.Id, "started", CancellationToken.None);
        await store.SetRunAsync(trigger.Id, "started", Guid.CreateVersion7(), CancellationToken.None);

        (await store.RunsInLastMinuteAsync(trigger.Id, CancellationToken.None)).Should().Be(1, "an event that started no run does not count");

        Clock.Advance(TimeSpan.FromSeconds(61));

        (await store.RunsInLastMinuteAsync(trigger.Id, CancellationToken.None)).Should().Be(0);
    }

    [Fact]
    public async Task ActiveRuns_ShouldCountPendingAndRunningRunsOfTheTrigger_Only()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var trigger = await SeedDueAsync(workflow);
        var other = await SeedDueAsync(workflow);
        var db = GetDbContext();

        foreach (var (owner, status) in new[] { (trigger.Id, WorkflowStatus.Pending), (trigger.Id, WorkflowStatus.Running), (trigger.Id, WorkflowStatus.Completed), (other.Id, WorkflowStatus.Running) })
            db.WorkflowRuns.Add(new WorkflowRun { Id = Guid.CreateVersion7(), ProjectId = workflow.ProjectId, WorkflowId = workflow.Id, CorrelationId = Guid.NewGuid(), Status = status, TriggerId = owner });

        await db.SaveChangesAsync();

        (await NewStore().ActiveRunsAsync(trigger.Id, CancellationToken.None)).Should().Be(2);
    }

    [Fact]
    public async Task RemoveEvent_ShouldLetTheEventBeHandledAgain()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();

        await store.TryAddEventAsync(trigger.Id, "k", CancellationToken.None);
        await store.RemoveEventAsync(trigger.Id, "k", CancellationToken.None);

        (await store.TryAddEventAsync(trigger.Id, "k", CancellationToken.None)).Should().BeTrue();
    }

    [Fact]
    public async Task ForgetEvents_ShouldForgetOnlyThatTriggersEvents()
    {
        await InitializeAsync();

        var workflow = await SeedWorkflowAsync();
        var first = await SeedDueAsync(workflow);
        var second = await SeedDueAsync(workflow);
        var store = NewStore();

        await store.TryAddEventAsync(first.Id, "a", CancellationToken.None);
        await store.TryAddEventAsync(second.Id, "a", CancellationToken.None);

        await store.ForgetEventsAsync(first.Id, CancellationToken.None);

        (await FiringCountAsync(first.Id)).Should().Be(0);
        (await FiringCountAsync(second.Id)).Should().Be(1);
    }

    [Fact]
    public async Task Prune_ShouldDeleteOnlyEventsNotSeenForTheRetention()
    {
        await InitializeAsync();

        var trigger = await SeedDueAsync(await SeedWorkflowAsync());
        var store = NewStore();

        await store.TryAddEventAsync(trigger.Id, "old", CancellationToken.None);
        await store.TryAddEventAsync(trigger.Id, "kept-seen", CancellationToken.None);
        Clock.Advance(TimeSpan.FromDays(29));
        await store.TryAddEventAsync(trigger.Id, "kept-seen", CancellationToken.None);
        await store.TryAddEventAsync(trigger.Id, "new", CancellationToken.None);
        Clock.Advance(TimeSpan.FromDays(2));

        var pruned = await store.PruneAsync(TimeSpan.FromDays(30), CancellationToken.None);

        pruned.Should().Be(1);
        (await GetDbContext().WorkflowTriggerFirings.Where(f => f.TriggerId == trigger.Id).Select(f => f.Key).ToListAsync()).Should().BeEquivalentTo(["kept-seen", "new"]);
    }

    #endregion
}
