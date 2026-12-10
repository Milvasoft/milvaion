using FluentAssertions;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvaion.Application.GitSync;
using Milvaion.Domain;
using static Milvaion.UnitTests.ApplicationTests.GitSync.GitOpsFormatTests;

namespace Milvaion.UnitTests.ApplicationTests.GitSync;

public class GitOpsPlannerTests
{
    private static GitOpsSnapshot Snapshot(params ScheduledJob[] jobs) => GitOpsFormat.FromProject(jobs, [], []);

    private static ScheduledJob Changed(ScheduledJob job, string data) => Job(job.DisplayName, job.Id, data);

    [Fact]
    public void FirstSync_ShouldCreateRepositoryItems_AndLeaveLocalOnesForThePush()
    {
        var inRepo = Job("Repo job");
        var local = Job("Local job");

        var plan = GitOpsPlanner.Plan(Snapshot(inRepo), Snapshot(local), null, GitConflictPolicy.Manual, false);

        plan.Items.Single(i => i.Id == inRepo.Id).Should().Match<GitSyncPlanItem>(i => i.Change == GitSyncChange.AddedInRepository && i.Action == GitSyncAction.Create && i.Selected);
        plan.Items.Single(i => i.Id == local.Id).Should().Match<GitSyncPlanItem>(i => i.Change == GitSyncChange.AddedInMilvaion && i.Action == GitSyncAction.None);
        plan.Summary.Creates.Should().Be(1);
        plan.Summary.PendingPush.Should().Be(1);
    }

    [Fact]
    public void ChangedInRepositoryOnly_ShouldUpdate()
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));

        var plan = GitOpsPlanner.Plan(Snapshot(Changed(job, """{"a":2}""")), Snapshot(job), state, GitConflictPolicy.Manual, false);
        var item = plan.Items.Single();

        item.Change.Should().Be(GitSyncChange.ChangedInRepository);
        item.Action.Should().Be(GitSyncAction.Update);
        item.Selected.Should().BeTrue();
        item.ChangedFields.Should().Equal("jobData");
    }

    [Fact]
    public void ChangedInMilvaionOnly_ShouldWaitForThePush()
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));

        var plan = GitOpsPlanner.Plan(Snapshot(job), Snapshot(Changed(job, """{"a":2}""")), state, GitConflictPolicy.Manual, false);

        plan.Items.Single().Change.Should().Be(GitSyncChange.ChangedInMilvaion);
        GitOpsPlanner.UnpulledChanges(plan).Should().BeEmpty();
    }

    [Theory]
    [InlineData(GitConflictPolicy.Manual, GitSyncAction.Update, false)]
    [InlineData(GitConflictPolicy.RepositoryWins, GitSyncAction.Update, true)]
    [InlineData(GitConflictPolicy.MilvaionWins, GitSyncAction.None, false)]
    public void ChangedOnBothSides_ShouldFollowThePolicy(GitConflictPolicy policy, GitSyncAction action, bool selected)
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));

        var plan = GitOpsPlanner.Plan(Snapshot(Changed(job, """{"a":2}""")), Snapshot(Changed(job, """{"a":3}""")), state, policy, false);
        var item = plan.Items.Single();

        item.Conflict.Should().BeTrue();
        item.Change.Should().Be(GitSyncChange.ChangedInBoth);
        item.Action.Should().Be(action);
        item.Selected.Should().Be(selected);
        GitOpsPlanner.UnpulledChanges(plan).Should().ContainSingle();
    }

    [Fact]
    public void ManualConflict_ShouldBeAppliedOnlyWhenChosen()
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));
        var plan = GitOpsPlanner.Plan(Snapshot(Changed(job, """{"a":2}""")), Snapshot(Changed(job, """{"a":3}""")), state, GitConflictPolicy.Manual, false);

        GitOpsPlanner.ItemsToApply(plan, null).Should().BeEmpty();
        GitOpsPlanner.ItemsToApply(plan, [$"job:{job.Id}"]).Should().ContainSingle();
    }

    [Fact]
    public void DeletedInRepository_ShouldDeleteOnlyWhenAllowed()
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));

        GitOpsPlanner.Plan(Snapshot(), Snapshot(job), state, GitConflictPolicy.Manual, false).Items.Single().Action.Should().Be(GitSyncAction.None);

        var allowed = GitOpsPlanner.Plan(Snapshot(), Snapshot(job), state, GitConflictPolicy.Manual, true).Items.Single();

        allowed.Change.Should().Be(GitSyncChange.DeletedInRepository);
        allowed.Action.Should().Be(GitSyncAction.Delete);
        allowed.Selected.Should().BeTrue();
    }

    [Fact]
    public void DeletedInMilvaion_ShouldNotBeRecreated()
    {
        var job = Job("J");
        var state = GitOpsPlanner.StateAfterPush(Snapshot(job));

        var item = GitOpsPlanner.Plan(Snapshot(job), Snapshot(), state, GitConflictPolicy.RepositoryWins, true).Items.Single();

        item.Change.Should().Be(GitSyncChange.DeletedInMilvaion);
        item.Action.Should().Be(GitSyncAction.None);
    }

    [Fact]
    public void WorkflowWithAMissingJob_ShouldNotBeSelected()
    {
        var repository = GitOpsFormat.FromProject([], [Flow("F", Guid.NewGuid())], []);

        var item = GitOpsPlanner.Plan(repository, Snapshot(), null, GitConflictPolicy.Manual, false).Items.Single();

        item.Action.Should().Be(GitSyncAction.Create);
        item.Selected.Should().BeFalse();
        item.Note.Should().Contain("neither in the project nor in the repository");
    }

    [Fact]
    public void ItemsToApply_ShouldCreateCalendarsAndJobsBeforeWorkflows()
    {
        var job = Job("J");
        var calendar = Calendar("C");

        job.ExclusionCalendarIds = [calendar.Id];

        var repository = GitOpsFormat.FromProject([job], [Flow("F", job.Id)], [calendar]);
        var plan = GitOpsPlanner.Plan(repository, Snapshot(), null, GitConflictPolicy.Manual, false);

        GitOpsPlanner.ItemsToApply(plan, null).Select(i => i.Kind).Should().Equal(GitItemKind.Calendar, GitItemKind.Job, GitItemKind.Workflow);
    }

    [Fact]
    public void StateAfterPull_ShouldRecordAppliedAndUnchangedItems()
    {
        var same = Job("Same");
        var added = Job("Added");
        var plan = GitOpsPlanner.Plan(Snapshot(same, added), Snapshot(same), null, GitConflictPolicy.Manual, false);

        var state = GitOpsPlanner.StateAfterPull(plan, null, GitOpsPlanner.ItemsToApply(plan, null));

        state.Keys.Should().BeEquivalentTo([$"job:{same.Id}", $"job:{added.Id}"]);

        // After that pull, the next plan has nothing to do.
        var next = GitOpsPlanner.Plan(Snapshot(same, added), Snapshot(same, added), state, GitConflictPolicy.Manual, false);

        next.Items.Should().OnlyContain(i => i.Change == GitSyncChange.Unchanged);
    }
}
