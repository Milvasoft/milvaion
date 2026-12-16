using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Durable;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using Milvasoft.Milvaion.Sdk.Worker.Testing;
using System.Text;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "Durable execution: StepAsync, SleepAsync, WaitForEventAsync, replay.")]
public class DurableExecutionTests
{
    private sealed class OrderJob : IAsyncJob
    {
        public int ChargeRuns { get; private set; }
        public int ShipRuns { get; private set; }
        public DurableEvent Approval { get; private set; }
        public int Charged { get; private set; }

        public async Task ExecuteAsync(IJobContext context)
        {
            Charged = await context.StepAsync("charge", _ =>
            {
                ChargeRuns++;
                return Task.FromResult(42);
            });

            await context.SleepAsync(TimeSpan.FromHours(1));

            Approval = await context.WaitForEventAsync("order.approved", TimeSpan.FromDays(1), "order-1");

            await context.StepAsync("ship", _ =>
            {
                ShipRuns++;
                return Task.CompletedTask;
            });
        }
    }

    private static Task<JobExecutionResult> RunAsync(IJobBase job, Func<JobTestRunner, JobTestRunner> setup = null)
    {
        var runner = JobTestRunner.For(job).WithLoggerFactory(NullLoggerFactory.Instance);

        return (setup?.Invoke(runner) ?? runner).RunAsync();
    }

    [Fact]
    public async Task FirstRun_ShouldRunTheStepOnce_AndSuspendAtALongSleep()
    {
        var job = new OrderJob();

        var result = await RunAsync(job);

        result.Status.Should().Be(JobOccurrenceStatus.Suspended);
        job.ChargeRuns.Should().Be(1);
        result.Durable.SuspendUntil.Should().BeCloseTo(DateTime.UtcNow.AddHours(1), TimeSpan.FromMinutes(1));
        result.Durable.WaitSeq.Should().BeNull();
        result.Durable.Checkpoints.Should().HaveCount(2);
        result.Durable.Checkpoints[0].Should().Match<DurableCheckpoint>(c => c.Seq == 0 && c.Kind == DurableCheckpointKind.Step && c.Name == "charge" && c.Result == "42" && c.Done);
        result.Durable.Checkpoints[1].Should().Match<DurableCheckpoint>(c => c.Seq == 1 && c.Kind == DurableCheckpointKind.Sleep && !c.Done);
    }

    [Fact]
    public async Task Resume_ShouldReplayFinishedSteps_AndSuspendAtTheEventWait()
    {
        var job = new OrderJob();
        var first = await RunAsync(job);

        var second = await RunAsync(job, r => r.ResumeFrom(first));

        second.Status.Should().Be(JobOccurrenceStatus.Suspended);
        job.ChargeRuns.Should().Be(1, "the step's result is replayed, not run again");
        job.Charged.Should().Be(42);
        second.Durable.WaitSeq.Should().Be(2);
        second.Durable.Checkpoints.Should().ContainSingle(c => c.Kind == DurableCheckpointKind.Event)
              .Which.Should().Match<DurableCheckpoint>(c => c.Name == "order.approved" && c.Correlation == "order-1" && !c.Done);
    }

    [Fact]
    public async Task Event_ShouldResumeWithItsPayload_AndFinishTheJob()
    {
        var job = new OrderJob();
        var first = await RunAsync(job);
        var runner = JobTestRunner.For(job).WithLoggerFactory(NullLoggerFactory.Instance).ResumeFrom(first);
        var second = await runner.RunAsync();

        var third = await runner.ResumeFrom(second, """{"approvedBy":"ayse"}""").RunAsync();

        third.Status.Should().Be(JobOccurrenceStatus.Completed);
        job.Approval.Received.Should().BeTrue();
        job.Approval.GetPayload<Dictionary<string, string>>()["approvedBy"].Should().Be("ayse");
        job.ChargeRuns.Should().Be(1);
        job.ShipRuns.Should().Be(1);
    }

    [Fact]
    public async Task Timeout_ShouldResumeWithoutTheEvent()
    {
        var job = new OrderJob();
        var runner = JobTestRunner.For(job).WithLoggerFactory(NullLoggerFactory.Instance);
        var first = await runner.RunAsync();
        var second = await runner.ResumeFrom(first).RunAsync();

        var third = await runner.ResumeFrom(second, eventPayload: null).RunAsync();

        third.Status.Should().Be(JobOccurrenceStatus.Completed);
        job.Approval.Received.Should().BeFalse();
        job.Approval.Payload.Should().BeNull();
    }

    [Fact]
    public async Task Resume_AfterADeadlineTheApiHasNotClosed_ShouldTimeOutInTheWorker()
    {
        var job = new OrderJob();
        var state = new DurableJobState
        {
            Resume = 2,
            Checkpoints =
            [
                new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "42", Done = true },
                new() { Seq = 1, Kind = DurableCheckpointKind.Sleep, Name = "sleep", Until = DateTime.UtcNow.AddHours(-2), Done = true },
                new() { Seq = 2, Kind = DurableCheckpointKind.Event, Name = "order.approved", Correlation = "order-1", Until = DateTime.UtcNow.AddSeconds(-1) },
            ],
        };

        var result = await RunAsync(job, r => r.WithDurableState(state));

        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        job.Approval.Received.Should().BeFalse();
    }

    [Fact]
    public async Task CrashAfterAStep_ShouldNotRunTheStepAgain_WhenTheCheckpointReachedTheApi()
    {
        // The worker died after it reported the charge step; the occurrence is sent again with that checkpoint.
        var job = new OrderJob();
        var state = new DurableJobState
        {
            Resume = 1,
            Checkpoints = [new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "7", Done = true }],
        };

        var result = await RunAsync(job, r => r.WithDurableState(state));

        job.ChargeRuns.Should().Be(0);
        job.Charged.Should().Be(7);
        result.Status.Should().Be(JobOccurrenceStatus.Suspended);
    }

    [Fact]
    public async Task Runtime_ShouldReportAFinishedStepRightAway_BeforeTheRunEnds()
    {
        var published = new List<DurableCheckpoint>();
        var runtime = new DurableRuntime(null, (checkpoint, _) =>
        {
            published.Add(checkpoint);
            return Task.CompletedTask;
        });

        await runtime.StepAsync("a", _ => Task.FromResult("x"), CancellationToken.None);

        published.Should().ContainSingle().Which.Should().Match<DurableCheckpoint>(c => c.Name == "a" && c.Result == "\"x\"" && c.Done);
    }

    [Fact]
    public async Task ChangedCode_ShouldFailPermanently_WithAClearError()
    {
        var job = new OrderJob();
        var state = new DurableJobState
        {
            Resume = 1,
            Checkpoints = [new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "reserve", Result = "1", Done = true }],
        };

        var result = await RunAsync(job, r => r.WithDurableState(state));

        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.IsPermanentFailure.Should().BeTrue();
        result.Exception.Should().Contain("does not match at position 0").And.Contain("step 'charge'").And.Contain("step 'reserve'");
    }

    [Fact]
    public async Task ARecordedResultOfAnotherType_ShouldFailPermanently()
    {
        var job = new OrderJob();
        var state = new DurableJobState
        {
            Resume = 1,
            Checkpoints = [new() { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "\"not a number\"", Done = true }],
        };

        var result = await RunAsync(job, r => r.WithDurableState(state));

        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.IsPermanentFailure.Should().BeTrue();
    }

    [Fact]
    public async Task ANewerProtocol_ShouldFailPermanently()
    {
        var result = await RunAsync(new OrderJob(), r => r.WithDurableState(new DurableJobState { Version = DurableProtocol.Version + 1, Resume = 1 }));

        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.IsPermanentFailure.Should().BeTrue();
        result.Exception.Should().Contain("Upgrade the worker SDK");
    }

    private sealed class SwallowingJob : IAsyncJob
    {
        public async Task ExecuteAsync(IJobContext context)
        {
            try
            {
                await context.SleepAsync(TimeSpan.FromMinutes(5));
            }
            catch (Exception)
            {
                // Wrong, but common.
            }
        }
    }

    [Fact]
    public async Task ASwallowedSuspension_ShouldStillSuspend()
    {
        var result = await RunAsync(new SwallowingJob());

        result.Status.Should().Be(JobOccurrenceStatus.Suspended);
        result.Durable.SuspendUntil.Should().NotBeNull();
    }

    private sealed class ShortSleepJob : IAsyncJob
    {
        public async Task ExecuteAsync(IJobContext context) => await context.SleepAsync(TimeSpan.FromMilliseconds(20));
    }

    [Fact]
    public async Task AShortSleep_ShouldWaitInTheWorker()
    {
        var result = await RunAsync(new ShortSleepJob());

        result.Status.Should().Be(JobOccurrenceStatus.Completed);
    }

    private sealed class ParallelJob : IAsyncJob
    {
        public Task ExecuteAsync(IJobContext context)
        {
            var gate = new TaskCompletionSource();

            var first = context.StepAsync("a", async _ =>
            {
                await gate.Task;
                return 1;
            });

            var second = context.StepAsync("b", _ => Task.FromResult(2));

            gate.SetResult();

            return Task.WhenAll(first, second);
        }
    }

    [Fact]
    public async Task ParallelDurableCalls_ShouldBeRefused()
    {
        var result = await RunAsync(new ParallelJob());

        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.Exception.Should().Contain("must not run in parallel");
    }

    [Fact]
    public async Task DuplicateDeliveryOfTheSameResume_ShouldReplayTheSameWay()
    {
        // The broker may deliver a resume twice; both runs replay the same history and stop at the same wait.
        var job = new OrderJob();
        var first = await RunAsync(job);
        var runner = JobTestRunner.For(job).WithLoggerFactory(NullLoggerFactory.Instance).ResumeFrom(first);

        var a = await runner.RunAsync();
        var b = await runner.RunAsync();

        a.Durable.WaitSeq.Should().Be(b.Durable.WaitSeq);
        job.ChargeRuns.Should().Be(1);
    }

    [Fact]
    public void TheJobMessageSentBack_ShouldLeaveOutTheOldDurableState()
    {
        var body = Encoding.UTF8.GetBytes("""{"id":"0193b7a4-0000-7000-8000-000000000001","jobNameInWorker":"OrderJob","Durable":{"resume":1,"checkpoints":[]},"jobData":"{}"}""");

        var job = JobConsumer.DurableJobBody(body);

        job["jobNameInWorker"]!.GetValue<string>().Should().Be("OrderJob");
        job.AsObject().ContainsKey("Durable").Should().BeFalse();
    }

    [Fact]
    public void ADirectCallOutsideAWorker_ShouldNotBeSupported()
    {
        IJobContext context = new BareContext();

        var act = () => context.SleepAsync(TimeSpan.FromSeconds(1));

        act.Should().ThrowAsync<NotSupportedException>();
    }

    private sealed class BareContext : IJobContext
    {
        public Guid OccurrenceId => Guid.Empty;
        public Milvasoft.Milvaion.Sdk.Domain.ScheduledJob Job => null;
        public string WorkerId => null;
        public CancellationToken CancellationToken => CancellationToken.None;
        public Milvasoft.Core.Abstractions.IMilvaLogger Logger => null;
        public Milvasoft.Milvaion.Sdk.Worker.Options.JobConsumerConfig ExecutorJobConsumerConfig => null;
        public T GetData<T>() where T : class => null;
        public void Log(string message) { }
        public void Log(Microsoft.Extensions.Logging.LogLevel level, string message, Dictionary<string, object> data = null, string category = "UserCode") { }
        public void LogInformation(string message, Dictionary<string, object> data = null) { }
        public void LogWarning(string message, Dictionary<string, object> data = null) { }
        public void LogError(string message, Exception ex = null, Dictionary<string, object> data = null) { }
        public List<OccurrenceLog> GetLogs() => [];
    }

    [Fact]
    public void JobSuspendedException_ShouldNotBeAPermanentFailure()
        => typeof(JobSuspendedException).IsSubclassOf(typeof(PermanentJobException)).Should().BeFalse();
}
