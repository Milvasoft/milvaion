using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Tests;

public class ReconcilerTests
{
    private static readonly TimeSpan _reapply = TimeSpan.FromMinutes(10);

    private readonly ManualClock _clock = new(new DateTimeOffset(2026, 12, 16, 22, 0, 0, TimeSpan.Zero));
    private readonly FakeStore _store = new();
    private readonly FakeApplier _applier = new();

    private Reconciler NewReconciler() => new(_store, new SingleRouter(_applier), _clock, _reapply, NullLogger<Reconciler>.Instance);

    [Fact]
    public async Task NewResource_GetsFinalizer_IsApplied_AndStatusRecordsTheAppliedVersion()
    {
        var job = Resources.Job(generation: 3);

        var outcome = await NewReconciler().ReconcileAsync(job, default);

        outcome.Should().Be(ReconcileOutcome.Applied);
        _store.Calls.Should().Equal("add-finalizer", "status:Ready");
        job.Finalizers.Should().Contain(ResourceKinds.Finalizer);
        _applier.Applies.Should().Be(1);

        var status = _store.LastStatus;
        status.ObservedGeneration.Should().Be(3);
        status.AppliedGeneration.Should().Be(3);
        status.AppliedSpecHash.Should().NotBeNullOrEmpty().And.Be(status.SpecHash);
        status.LastAppliedTime.Should().Be(_clock.Now);
        status.LastError.Should().BeNull();
        status.Message.Should().Be("applied nightly");
        status.MilvaionName.Should().Be("nightly");
        status.MilvaionId.Should().Be("id-1");
    }

    [Fact]
    public async Task UnchangedResource_IsNotAppliedAgain_UntilTheReapplyIntervalPasses()
    {
        var job = Resources.Job();
        var reconciler = NewReconciler();

        await reconciler.ReconcileAsync(job, default);

        // The status write comes back as a watch event.
        _clock.Advance(TimeSpan.FromMinutes(9));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.UpToDate);
        _applier.Applies.Should().Be(1);

        _clock.Advance(TimeSpan.FromMinutes(2));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Applied);
        _applier.Applies.Should().Be(2);
    }

    [Fact]
    public async Task ChangedSpec_IsAppliedAtOnce()
    {
        var reconciler = NewReconciler();
        var job = Resources.Job();
        await reconciler.ReconcileAsync(job, default);

        var edited = Resources.Job(generation: 2, spec: """{"worker":"http-worker","jobName":"HttpJob","cron":"0 0 3 * * *"}""", status: job.Status);
        edited.Finalizers.Add(ResourceKinds.Finalizer);

        (await reconciler.ReconcileAsync(edited, default)).Should().Be(ReconcileOutcome.Applied);
        _store.LastStatus.AppliedGeneration.Should().Be(2);
        _store.LastStatus.AppliedSpecHash.Should().NotBe(job.Status.AppliedSpecHash);
    }

    [Fact]
    public async Task SameSpecWithKeysInAnotherOrder_IsTheSameVersion()
    {
        var reconciler = NewReconciler();
        var job = Resources.Job();
        await reconciler.ReconcileAsync(job, default);

        var reordered = Resources.Job(spec: """{"cron":"0 0 2 * * *","jobName":"HttpJob","worker":"http-worker"}""", status: job.Status);
        reordered.Finalizers.Add(ResourceKinds.Finalizer);

        (await reconciler.ReconcileAsync(reordered, default)).Should().Be(ReconcileOutcome.UpToDate);
    }

    [Fact]
    public async Task FailedApply_IsRecorded_AndRetriedOnlyAfterTheBackoff()
    {
        _applier.Failures.Enqueue(new ApplyException("worker 'http-worker' not found"));
        _applier.Failures.Enqueue(new ApplyException("still not found"));
        var reconciler = NewReconciler();
        var job = Resources.Job();

        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Failed);
        _store.LastStatus.Phase.Should().Be(Reconciler.Failed);
        _store.LastStatus.LastError.Should().Be("worker 'http-worker' not found");
        _store.LastStatus.Failures.Should().Be(1);
        _store.LastStatus.AppliedGeneration.Should().BeNull();

        _clock.Advance(TimeSpan.FromSeconds(5));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Waiting);
        _applier.Applies.Should().Be(1);

        _clock.Advance(TimeSpan.FromSeconds(6));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Failed);
        _store.LastStatus.Failures.Should().Be(2);
        _store.LastStatus.LastError.Should().Be("still not found");

        // 20 s after the second failure.
        _clock.Advance(TimeSpan.FromSeconds(15));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Waiting);
        _clock.Advance(TimeSpan.FromSeconds(6));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Applied);
        _store.LastStatus.Failures.Should().Be(0);
        _store.LastStatus.LastError.Should().BeNull();
        _store.LastStatus.Phase.Should().Be(Reconciler.Ready);
    }

    [Fact]
    public async Task FailedApply_KeepsTheLastAppliedVersion()
    {
        var reconciler = NewReconciler();
        var job = Resources.Job();
        await reconciler.ReconcileAsync(job, default);
        var applied = job.Status.AppliedSpecHash;

        _applier.Failures.Enqueue(new ApplyException("refusing to overwrite 1 workflow(s)"));
        var edited = Resources.Job(generation: 2, spec: """{"worker":"http-worker","jobName":"HttpJob","cron":"0 5 * * * *"}""", status: job.Status);
        edited.Finalizers.Add(ResourceKinds.Finalizer);

        await reconciler.ReconcileAsync(edited, default);

        _store.LastStatus.Phase.Should().Be(Reconciler.Failed);
        _store.LastStatus.ObservedGeneration.Should().Be(2);
        _store.LastStatus.AppliedGeneration.Should().Be(1);
        _store.LastStatus.AppliedSpecHash.Should().Be(applied);
    }

    [Fact]
    public async Task InvalidSpec_IsReportedOnce()
    {
        _applier.RenderError = new ApplyException("spec.weekdays: 'Funday' is not a weekday");
        var reconciler = NewReconciler();
        var job = Resources.Job();

        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Invalid);
        _store.LastStatus.LastError.Should().Contain("Funday");

        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.UpToDate);
        _applier.Applies.Should().Be(0);
        _store.Calls.Count(c => c.StartsWith("status")).Should().Be(1);
    }

    [Fact]
    public void Backoff_DoublesFromTenSeconds_UpToFiveMinutes()
    {
        Reconciler.Backoff(0).Should().Be(TimeSpan.Zero);
        Reconciler.Backoff(1).Should().Be(TimeSpan.FromSeconds(10));
        Reconciler.Backoff(2).Should().Be(TimeSpan.FromSeconds(20));
        Reconciler.Backoff(5).Should().Be(TimeSpan.FromSeconds(160));
        Reconciler.Backoff(6).Should().Be(TimeSpan.FromMinutes(5));
        Reconciler.Backoff(100).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public async Task DeletedResource_IsDeletedInMilvaion_ThenReleased()
    {
        var job = Resources.Job(deleting: true);

        (await NewReconciler().ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Deleted);

        _applier.Deletes.Should().Be(1);
        _store.Calls.Should().Equal("remove-finalizer");
        job.Finalizers.Should().BeEmpty();
    }

    [Fact]
    public async Task DeletedResource_WithOrphanPolicy_LeavesTheItem()
    {
        var job = Resources.Job(deleting: true, annotations: new() { [ResourceKinds.DeletionPolicyAnnotation] = "Orphan" });

        (await NewReconciler().ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Deleted);

        _applier.Deletes.Should().Be(0);
        _store.Calls.Should().Equal("remove-finalizer");
    }

    [Fact]
    public async Task FailedDelete_KeepsTheFinalizer_AndRetriesAfterTheBackoff()
    {
        _applier.Failures.Enqueue(new ApplyException("Calendar 'holidays' is used by 1 job(s)"));
        var reconciler = NewReconciler();
        var job = Resources.Job(deleting: true);

        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Failed);
        _store.Calls.Should().Equal("status:Deleting");
        job.Finalizers.Should().Contain(ResourceKinds.Finalizer);
        _store.LastStatus.LastError.Should().Contain("used by");

        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Waiting);

        _clock.Advance(TimeSpan.FromSeconds(11));
        (await reconciler.ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.Deleted);
        _store.Calls.Last().Should().Be("remove-finalizer");
    }

    [Fact]
    public async Task DeletedResource_WithoutOurFinalizer_IsLeftAlone()
    {
        var job = Resources.Job(deleting: true);
        job.Finalizers.Clear();

        (await NewReconciler().ReconcileAsync(job, default)).Should().Be(ReconcileOutcome.UpToDate);

        _applier.Deletes.Should().Be(0);
        _store.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ResourceWithTheFinalizer_DoesNotAddItAgain()
    {
        var job = Resources.Job();
        job.Finalizers.Add(ResourceKinds.Finalizer);

        await NewReconciler().ReconcileAsync(job, default);

        _store.Calls.Should().NotContain("add-finalizer");
    }
}
