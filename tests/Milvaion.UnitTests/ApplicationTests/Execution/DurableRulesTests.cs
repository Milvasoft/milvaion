using FluentAssertions;
using Milvaion.Application.Execution;
using Milvaion.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Execution;

[Trait("Application Unit Tests", "How status updates and events change a durable state.")]
public class DurableRulesTests
{
    private static readonly DateTime _now = new(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc);

    private static DurableState State(int resume = 0, int? suspendedRun = null) => new()
    {
        OccurrenceId = Guid.CreateVersion7(),
        ProjectId = 1,
        Resume = resume,
        SuspendedRun = suspendedRun,
        Job = """{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob"}""",
    };

    private static JobStatusUpdateMessage Message(JobOccurrenceStatus status, int? resume, int? attempt = null) => new()
    {
        OccurrenceId = Guid.CreateVersion7(),
        Status = status,
        Resume = resume,
        Attempt = attempt,
    };

    private static DurableCheckpoint Wait(int seq, string name = "approved", string correlation = null, bool done = false) => new()
    {
        Seq = seq,
        Kind = DurableCheckpointKind.Event,
        Name = name,
        Correlation = correlation,
        Until = _now.AddHours(1),
        Done = done,
        CreatedAt = _now.AddMinutes(-1),
    };

    [Fact]
    public void Judge_ShouldApply_WhenThereIsNoState() => DurableRules.Judge(null, Message(JobOccurrenceStatus.Running, null)).Should().Be(DurableRules.Verdict.Apply);

    [Fact]
    public void Judge_ShouldFlagAnOldWorker_ThatPickedUpAResume()
        => DurableRules.Judge(State(resume: 1), Message(JobOccurrenceStatus.Running, resume: null)).Should().Be(DurableRules.Verdict.OldWorker);

    [Fact]
    public void Judge_ShouldLeaveOutUpdatesOfAnEarlierRun()
        => DurableRules.Judge(State(resume: 2), Message(JobOccurrenceStatus.Completed, resume: 1)).Should().Be(DurableRules.Verdict.Stale);

    [Fact]
    public void Judge_ShouldLeaveOutAHeartbeatOfARunThatSuspended()
        => DurableRules.Judge(State(resume: 0, suspendedRun: 0), Message(JobOccurrenceStatus.Running, resume: 0)).Should().Be(DurableRules.Verdict.Stale);

    [Fact]
    public void Judge_ShouldApplyARepeatedSuspension_OfTheSameRun()
        => DurableRules.Judge(State(resume: 0, suspendedRun: 0), Message(JobOccurrenceStatus.Suspended, resume: 0)).Should().Be(DurableRules.Verdict.Apply);

    [Fact]
    public void Judge_ShouldApply_AnUpdateOfAnotherAttempt()
        => DurableRules.Judge(State(resume: 3), Message(JobOccurrenceStatus.Running, resume: null, attempt: 2)).Should().Be(DurableRules.Verdict.Apply);

    [Fact]
    public void FailAsOldWorker_ShouldTurnTheUpdateIntoAPermanentFailure()
    {
        var message = Message(JobOccurrenceStatus.Completed, null);

        DurableRules.FailAsOldWorker(message, _now);

        message.Status.Should().Be(JobOccurrenceStatus.Failed);
        message.Exception.Should().StartWith("[PERMANENT FAILURE]").And.Contain("does not support durable execution");
        message.EndTime.Should().Be(_now);
    }

    [Fact]
    public void Merge_ShouldKeepTheFirstResult_WhenACrashedRunReportsAgain()
    {
        var checkpoints = new List<DurableCheckpoint> { new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "1", Done = true } };

        var changed = DurableRules.Merge(checkpoints, [new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "2", Done = true }]);

        changed.Should().BeFalse();
        checkpoints.Single().Result.Should().Be("1");
    }

    [Fact]
    public void Merge_ShouldCloseAnOpenCall_AndAddNewOnesInOrder()
    {
        var checkpoints = new List<DurableCheckpoint> { new() { Seq = 1, Kind = DurableCheckpointKind.Sleep, Name = "sleep" } };

        DurableRules.Merge(checkpoints,
        [
            new() { Seq = 2, Kind = DurableCheckpointKind.Step, Name = "ship", Done = true },
            new() { Seq = 1, Kind = DurableCheckpointKind.Sleep, Name = "sleep", Done = true },
            new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Done = true },
        ]);

        checkpoints.Select(c => c.Seq).Should().Equal(0, 1, 2);
        checkpoints.Should().OnlyContain(c => c.Done);
    }

    [Fact]
    public void Merge_ShouldIgnoreACheckpointWithATooLargeResult()
    {
        var checkpoints = new List<DurableCheckpoint>();

        DurableRules.Merge(checkpoints, [new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "big", Result = new string('x', DurableProtocol.MaxResultLength + 1), Done = true }]);

        checkpoints.Should().BeEmpty();
    }

    [Fact]
    public void Suspend_AtASleep_ShouldSetTheTimer()
    {
        var state = State();
        var checkpoints = new List<DurableCheckpoint> { new() { Seq = 0, Kind = DurableCheckpointKind.Sleep, Name = "sleep", Until = _now.AddHours(1) } };

        var wait = DurableRules.Suspend(state, checkpoints, new DurableReport { SuspendUntil = _now.AddHours(1) }, run: 0, _now);

        wait.Should().BeNull();
        state.SuspendedRun.Should().Be(0);
        state.SuspendedUntil.Should().Be(_now.AddHours(1));
        state.WaitEvent.Should().BeNull();
    }

    [Fact]
    public void Suspend_AtAWait_ShouldRememberTheEvent()
    {
        var state = State();
        var checkpoints = new List<DurableCheckpoint> { Wait(0, correlation: "order-1") };

        var wait = DurableRules.Suspend(state, checkpoints, new DurableReport { SuspendUntil = _now.AddHours(1), WaitSeq = 0 }, run: 0, _now);

        wait.Should().NotBeNull();
        state.WaitEvent.Should().Be("approved");
        state.WaitCorrelation.Should().Be("order-1");
        state.WaitSeq.Should().Be(0);
    }

    [Fact]
    public void Deliver_ShouldGiveTheEventOnce_AndIgnoreADuplicate()
    {
        var state = State();
        var checkpoints = new List<DurableCheckpoint> { Wait(0) };
        DurableRules.Suspend(state, checkpoints, new DurableReport { SuspendUntil = _now.AddHours(1), WaitSeq = 0 }, 0, _now);

        DurableRules.Deliver(state, checkpoints, "approved", null, """{"by":"a"}""", _now).Should().BeTrue();
        DurableRules.Deliver(state, checkpoints, "approved", null, """{"by":"b"}""", _now.AddSeconds(1)).Should().BeFalse();

        checkpoints.Single().Result.Should().Be("""{"by":"a"}""");
        state.SuspendedUntil.Should().Be(_now, "the occurrence resumes right away");
    }

    [Theory]
    [InlineData("other", null, false)]
    [InlineData("approved", "order-2", false)]
    [InlineData("approved", "order-1", true)]
    public void Deliver_ShouldMatchTheNameAndTheCorrelation(string name, string correlation, bool expected)
    {
        var state = State();
        var checkpoints = new List<DurableCheckpoint> { Wait(0, correlation: "order-1") };
        DurableRules.Suspend(state, checkpoints, new DurableReport { SuspendUntil = _now.AddHours(1), WaitSeq = 0 }, 0, _now);

        DurableRules.Deliver(state, checkpoints, name, correlation, "null", _now).Should().Be(expected);
    }

    [Fact]
    public void Deliver_ToAWaitWithoutCorrelation_ShouldAcceptAnyCorrelation()
    {
        var state = State();
        var checkpoints = new List<DurableCheckpoint> { Wait(0) };
        DurableRules.Suspend(state, checkpoints, new DurableReport { SuspendUntil = _now.AddHours(1), WaitSeq = 0 }, 0, _now);

        DurableRules.Deliver(state, checkpoints, "approved", "anything", "1", _now).Should().BeTrue();
    }

    [Fact]
    public void EventsSince_ShouldSkipTheEventAnEarlierWaitTook()
    {
        var earlier = Wait(0, done: true);
        earlier.DoneAt = _now.AddSeconds(-5);
        var current = Wait(1);
        current.CreatedAt = _now.AddSeconds(-2);

        var since = DurableRules.EventsSince([earlier, current], current);

        since.Should().BeAfter(earlier.DoneAt.Value);
    }

    [Fact]
    public void EventsSince_ShouldReachALittleBeforeTheWait()
    {
        var current = Wait(0);

        DurableRules.EventsSince([current], current).Should().Be(current.CreatedAt - DurableRules.EventGrace);
    }

    [Fact]
    public void ResumeMessage_ShouldTimeOutAWaitPastItsDeadline_AndCarryTheNextRun()
    {
        var state = State(resume: 1);
        var wait = Wait(0);
        wait.Until = _now.AddSeconds(-1);
        state.WaitSeq = 0;
        state.Job = """{"id":"0193b7a4-0000-7000-8000-000000000001","Durable":{"resume":0}}""";

        var job = DurableRules.ResumeMessage(state, [wait], _now);

        wait.Done.Should().BeTrue();
        wait.TimedOut.Should().BeTrue();
        job.ContainsKey("Durable").Should().BeFalse();

        var durable = job["durable"].Deserialize<DurableJobState>(DurableRules.Json);
        durable.Resume.Should().Be(2);
        durable.Checkpoints.Single().TimedOut.Should().BeTrue();
    }

    [Fact]
    public void ResumeMessage_ShouldBeReadByTheWorkerSdk()
    {
        var state = State(resume: 0);
        var checkpoints = new List<DurableCheckpoint> { new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "42", Done = true } };

        var job = DurableRules.ResumeMessage(state, checkpoints, _now);

        var scheduled = JsonSerializer.Deserialize<Milvasoft.Milvaion.Sdk.Domain.ScheduledJob>(job.ToJsonString(), new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        scheduled.Durable.Resume.Should().Be(1);
        scheduled.Durable.Checkpoints.Single().Result.Should().Be("42");
    }

    [Fact]
    public void Reset_ShouldStartANewAttemptFromTheBeginning()
    {
        var state = State(resume: 3, suspendedRun: 3);
        state.Checkpoints = """[{"seq":0}]""";

        DurableRules.Reset(state, attempt: 2, _now);

        state.Attempt.Should().Be(2);
        state.Resume.Should().Be(0);
        state.SuspendedRun.Should().BeNull();
        state.Checkpoints.Should().Be("[]");
        DurableRules.Read(state).Should().BeEmpty();
    }

    [Fact]
    public void ReadAndWrite_ShouldRoundTrip()
    {
        var state = State();
        DurableRules.Write(state, [Wait(1), new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "a", Result = "\"x\"", Done = true }]);

        var read = DurableRules.Read(state);

        read.Select(c => c.Seq).Should().Equal(0, 1);
        read[0].Result.Should().Be("\"x\"");
        JsonNode.Parse(state.Checkpoints).Should().NotBeNull();
    }
}
