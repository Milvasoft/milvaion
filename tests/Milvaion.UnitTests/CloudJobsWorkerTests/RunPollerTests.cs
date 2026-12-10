using CloudJobsWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace Milvaion.UnitTests.CloudJobsWorkerTests;

[Trait("Worker Unit Tests", "CloudJobsWorker: the shared poll-until-terminal helper.")]
public class RunPollerTests
{
    /// <summary>
    /// Plays back a list of statuses (or exceptions), repeating the last one, and records the calls.
    /// </summary>
    private sealed class FakeStatusSource(params object[] script)
    {
        public int Calls { get; private set; }
        public int CancelCalls { get; private set; }
        public List<string> Logs { get; } = [];
        public List<string> Warnings { get; } = [];

        public Task<RunStatus> GetStatus(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var step = script[Math.Min(Calls, script.Length - 1)];
            Calls++;

            return step switch
            {
                Exception ex => Task.FromException<RunStatus>(ex),
                RunStatus status => Task.FromResult(status),
                _ => throw new InvalidOperationException("bad script")
            };
        }

        public Task Cancel(CancellationToken cancellationToken)
        {
            CancelCalls++;
            return Task.CompletedTask;
        }

        public Task<RunStatus> Wait(PollSettings settings, CancellationToken cancellationToken = default, bool canCancel = true)
            => RunPoller.WaitAsync("Test run", GetStatus, settings, Logs.Add, Warnings.Add, canCancel ? Cancel : null, cancellationToken);
    }

    private static RunStatus Running(string state = "RUNNING") => new(RunPhase.Running, state);

    private static PollSettings Fast(TimeSpan? timeout = null, bool cancelOnTimeout = true) => new()
    {
        Interval = TimeSpan.FromMilliseconds(5),
        Timeout = timeout ?? TimeSpan.FromSeconds(10),
        CancelRemoteOnTimeout = cancelOnTimeout,
        MaxConsecutiveErrors = 3
    };

    [Fact]
    public async Task Wait_ShouldReturnTheFinalStatus_WhenTheRunSucceeds()
    {
        var source = new FakeStatusSource(Running("QUEUED"), Running(), Running(), new RunStatus(RunPhase.Succeeded, "SUCCEEDED", "done"));

        var status = await source.Wait(Fast());

        status.State.Should().Be("SUCCEEDED");
        status.Message.Should().Be("done");
        source.Calls.Should().Be(4);
        source.CancelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Wait_ShouldLogEachChangeOfState_Once()
    {
        var source = new FakeStatusSource(Running("QUEUED"), Running(), Running(), Running(), new RunStatus(RunPhase.Succeeded, "SUCCEEDED"));

        await source.Wait(Fast());

        source.Logs.Should().HaveCount(3);
        source.Logs[0].Should().StartWith("Test run: QUEUED");
        source.Logs[1].Should().StartWith("Test run: RUNNING");
        source.Logs[2].Should().StartWith("Test run: SUCCEEDED after");
    }

    [Fact]
    public async Task Wait_ShouldThrowRemoteRunFailed_WhenTheRunFails()
    {
        var failed = new RunStatus(RunPhase.Failed, "FAILED", "OutOfMemory in stage 3");
        var source = new FakeStatusSource(Running(), failed);

        var act = () => source.Wait(Fast());

        var error = (await act.Should().ThrowAsync<RemoteRunFailedException>()).Which;

        error.Should().BeAssignableTo<PermanentJobException>("a failed run is not retried");
        error.Status.Should().Be(failed);
        error.Message.Should().Be("Test run ended in state FAILED: OutOfMemory in stage 3");
        source.CancelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Wait_ShouldTimeOut_AndStopTheRemoteRun()
    {
        var source = new FakeStatusSource(Running());

        var act = () => source.Wait(Fast(TimeSpan.FromMilliseconds(80)));

        var error = (await act.Should().ThrowAsync<RemoteRunTimeoutException>()).Which;

        error.Cancelled.Should().BeTrue();
        error.LastStatus.State.Should().Be("RUNNING");
        error.Message.Should().Contain("asked to stop");
        source.CancelCalls.Should().Be(1);
        source.Calls.Should().BeGreaterThan(1);
    }

    [Fact]
    public async Task Wait_ShouldLeaveTheRunAlone_OnTimeout_WhenAskedTo()
    {
        var source = new FakeStatusSource(Running());

        var act = () => source.Wait(Fast(TimeSpan.FromMilliseconds(40), cancelOnTimeout: false));

        (await act.Should().ThrowAsync<RemoteRunTimeoutException>()).Which.Cancelled.Should().BeFalse();
        source.CancelCalls.Should().Be(0);
    }

    [Fact]
    public async Task Wait_ShouldStopTheRemoteRun_WhenTheJobIsCancelled()
    {
        var source = new FakeStatusSource(Running());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));

        var act = () => source.Wait(Fast(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        source.CancelCalls.Should().Be(1);
        source.Warnings.Should().Contain(w => w.Contains("cancelled"));
    }

    [Fact]
    public async Task Wait_ShouldWarn_WhenTheRunCannotBeStopped()
    {
        var source = new FakeStatusSource(Running());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        var act = () => source.Wait(Fast(), cts.Token, canCancel: false);

        await act.Should().ThrowAsync<OperationCanceledException>();
        source.Warnings.Should().Contain(w => w.Contains("keeps running"));
    }

    [Fact]
    public async Task Wait_ShouldRideOutTransientStatusErrors()
    {
        var source = new FakeStatusSource(Running(), new HttpRequestException("503"), new TimeoutException("slow"), new RunStatus(RunPhase.Succeeded, "SUCCEEDED"));

        var status = await source.Wait(Fast());

        status.Phase.Should().Be(RunPhase.Succeeded);
        source.Warnings.Should().HaveCount(2);
    }

    [Fact]
    public async Task Wait_ShouldGiveUp_AfterTooManyStatusErrorsInARow()
    {
        var source = new FakeStatusSource(Running(), new HttpRequestException("down"));

        var act = () => source.Wait(Fast());

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("3 time(s) in a row");
        source.Calls.Should().Be(4);
    }

    [Fact]
    public async Task Wait_ShouldNotRetryPermanentStatusErrors()
    {
        var source = new FakeStatusSource(new PermanentJobException("403 Forbidden"));

        var act = () => source.Wait(Fast());

        await act.Should().ThrowAsync<PermanentJobException>().WithMessage("403 Forbidden");
        source.Calls.Should().Be(1);
    }

    [Fact]
    public async Task Wait_ShouldLogProgress_OfALongUnchangedState()
    {
        var source = new FakeStatusSource(Running(), Running(), Running(), Running(), new RunStatus(RunPhase.Succeeded, "SUCCEEDED"));
        var settings = new PollSettings { Interval = TimeSpan.FromMilliseconds(5), Timeout = TimeSpan.FromSeconds(10), ProgressLogInterval = TimeSpan.Zero };

        await RunPoller.WaitAsync("Test run", source.GetStatus, settings, source.Logs.Add, source.Warnings.Add, null, CancellationToken.None);

        source.Logs.Count(l => l.Contains("RUNNING")).Should().Be(4);
    }

    [Theory]
    [InlineData(5, "5s")]
    [InlineData(200, "3m 20s")]
    [InlineData(3900, "1h 5m")]
    public void Describe_ShouldBeShort(int seconds, string expected) => RunPoller.Describe(TimeSpan.FromSeconds(seconds)).Should().Be(expected);
}
