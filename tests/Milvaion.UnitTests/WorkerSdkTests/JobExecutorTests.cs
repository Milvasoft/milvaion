using FluentAssertions;
using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Moq;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "JobExecutor unit tests.")]
public class JobExecutorTests
{
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly Mock<IMilvaLogger> _loggerMock;
    private readonly JobExecutor _jobExecutor;

    public JobExecutorTests()
    {
        _loggerFactoryMock = new Mock<ILoggerFactory>();
        _loggerMock = new Mock<IMilvaLogger>();

        _loggerFactoryMock.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(new Mock<ILogger>().Object);

        _jobExecutor = new JobExecutor(_loggerFactoryMock.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCompleted_WhenAsyncJobExecutesSuccessfully()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestAsyncJob");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).Returns(Task.CompletedTask);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.CorrelationId.Should().Be(correlationId);
        result.JobId.Should().Be(jobId);
        result.WorkerId.Should().Contain(workerId);
        result.DurationMs.Should().BeGreaterOrEqualTo(0);
        result.Exception.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCompleted_WhenAsyncJobWithResultReturnsValue()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestAsyncJobWithResult");
        var expectedResult = "Job completed successfully with result";

        var mockJob = new Mock<IAsyncJobWithResult<string>>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).ReturnsAsync(expectedResult);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.Result.Should().Be(expectedResult);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCompleted_WhenSyncJobExecutesSuccessfully()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestSyncJob");

        var mockJob = new Mock<IJob>();
        mockJob.Setup(x => x.Execute(It.IsAny<IJobContext>()));

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.Exception.Should().BeNull();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCompleted_WhenSyncJobWithResultReturnsValue()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestSyncJobWithResult");
        var expectedResult = "Sync job result";

        var mockJob = new Mock<IJobWithResult<string>>();
        mockJob.Setup(x => x.Execute(It.IsAny<IJobContext>())).Returns(expectedResult);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.Result.Should().Be(expectedResult);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReportPermanentFailure_WhenSyncJobWithResultThrowsPermanentException()
    {
        // Arrange
        var mockJob = new Mock<IJobWithResult<string>>();
        mockJob.Setup(x => x.Execute(It.IsAny<IJobContext>())).Throws(new Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException("bad data"));

        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, CreateScheduledJob(Guid.CreateVersion7(), "SyncResult"), Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 60 }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.IsPermanentFailure.Should().BeTrue();
        result.Exception.Should().NotContain("TargetInvocationException");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReportRetryAfter_WhenJobThrowsRetryAfterException()
    {
        // Arrange
        var retryAt = DateTime.UtcNow.AddHours(2);
        var mockJob = new Mock<IJobWithResult<string>>();
        mockJob.Setup(x => x.Execute(It.IsAny<IJobContext>())).Throws(new Milvasoft.Milvaion.Sdk.Worker.Exceptions.RetryAfterException(retryAt, "quota"));

        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, CreateScheduledJob(Guid.CreateVersion7(), "SyncResult"), Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 60 }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.RetryAfter.Should().Be(retryAt);
        result.IsPermanentFailure.Should().BeFalse();
        result.Exception.Should().Contain("quota");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReportCancelled_WhenSyncJobWithResultIsCancelled()
    {
        // Arrange
        var mockJob = new Mock<IJobWithResult<string>>();
        mockJob.Setup(x => x.Execute(It.IsAny<IJobContext>())).Throws(new OperationCanceledException());

        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, CreateScheduledJob(Guid.CreateVersion7(), "SyncResult"), Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 60 }, CancellationToken.None);

        // Assert
        result.Status.Should().Be(JobOccurrenceStatus.Cancelled);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnFailed_WhenJobThrowsException()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestFailingJob");
        var expectedException = new InvalidOperationException("Test exception message");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).ThrowsAsync(expectedException);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.Exception.Should().Contain("InvalidOperationException");
        result.Exception.Should().Contain("Test exception message");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCancelled_WhenCancellationIsRequested()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestCancellableJob");

        var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .ThrowsAsync(new OperationCanceledException());

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            cts.Token);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Cancelled);
        result.Exception.Should().Contain("cancelled");
        result.Result.Should().BeNull("why the job stopped is an error, not the output of a workflow step");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnTimedOut_WhenJobExceedsTimeout()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestTimeoutJob");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .Returns<IJobContext>(async ctx =>
               {
                   // Use the context's cancellation token so it can be cancelled by timeout
                   await Task.Delay(5000, ctx.CancellationToken);
               });

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 1 }; // 1 second timeout
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.TimedOut);
        result.Exception.Should().Contain("timeout");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ShouldReturnTimedOut_WhenJobIgnoresItsToken(bool blocksSynchronously)
    {
        // Found by the failure-injection suite: a body that takes no token kept the occurrence Running until it returned
        // by itself, and was then reported Completed, however long past its timeout that was.
        var scheduledJob = CreateScheduledJob(Guid.CreateVersion7(), "HangingJob");
        using var release = new ManualResetEventSlim();

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .Returns<IJobContext>(_ =>
               {
                   if (blocksSynchronously)
                   {
                       release.Wait(TimeSpan.FromSeconds(30));
                       return Task.CompletedTask;
                   }

                   return Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None);
               });

        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, scheduledJob, Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 1 }, CancellationToken.None);

        release.Set();

        result.Status.Should().Be(JobOccurrenceStatus.TimedOut);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10), "the timeout does not wait for the body");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnCancelled_WhenJobIgnoresACancellation()
    {
        var scheduledJob = CreateScheduledJob(Guid.CreateVersion7(), "HangingJob");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).Returns<IJobContext>(_ => Task.Delay(TimeSpan.FromSeconds(30), CancellationToken.None));

        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, scheduledJob, Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 60 }, cancel.Token);

        result.Status.Should().Be(JobOccurrenceStatus.Cancelled);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldPopulateLogs_WhenJobLogsMessages()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestLoggingJob");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .Callback<IJobContext>(ctx =>
               {
                   ctx.LogInformation("Test log message");
                   ctx.LogWarning("Test warning");
               })
               .Returns(Task.CompletedTask);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.Logs.Should().NotBeEmpty();
        result.Logs.Should().Contain(l => l.Message == "Test log message");
        result.Logs.Should().Contain(l => l.Message == "Test warning");
    }

    [Fact]
    public async Task ExecuteAsync_ShouldTrackDuration_Accurately()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestDurationJob");
        var delayMs = 100;

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .Returns(Task.Delay(delayMs));

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.DurationMs.Should().BeGreaterOrEqualTo(delayMs - 20); // Allow some tolerance
        result.StartTime.Should().BeBefore(result.EndTime);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldUseNoTimeout_WhenTimeoutIsZero()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestNoTimeoutJob");

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).Returns(Task.CompletedTask);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 0 }; // No timeout
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReturnDefaultResult_WhenAsyncJobWithResultReturnsNull()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestNullResultJob");

        var mockJob = new Mock<IAsyncJobWithResult<string>>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).ReturnsAsync((string)null);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Completed);
        result.Result.Should().Contain("completed successfully"); // Default message
    }

    [Fact]
    public async Task ExecuteAsync_ShouldFormatExceptionWithInnerException_WhenJobThrowsNestedExceptions()
    {
        // Arrange
        var correlationId = Guid.CreateVersion7();
        var jobId = Guid.CreateVersion7();
        var workerId = "test-worker";
        var scheduledJob = CreateScheduledJob(jobId, "TestNestedExceptionJob");
        var innerException = new ArgumentException("Inner error");
        var outerException = new InvalidOperationException("Outer error", innerException);

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>())).ThrowsAsync(outerException);

        var jobConsumerConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 60 };
        var workerOptions = new WorkerOptions { WorkerId = workerId };
        workerOptions.RegenerateInstanceId();

        // Act
        var result = await _jobExecutor.ExecuteAsync(
            mockJob.Object,
            scheduledJob,
            correlationId,
            null,
            workerOptions,
            jobConsumerConfig,
            CancellationToken.None);

        // Assert
        result.Should().NotBeNull();
        result.Status.Should().Be(JobOccurrenceStatus.Failed);
        result.Exception.Should().Contain("Outer error");
        result.Exception.Should().Contain("Inner error");
        result.Exception.Should().Contain("Inner Exception");
    }

    [Fact]
    public async Task WarnIfStillRunningAsync_ShouldNotWarn_WhenTheJobStopsWithinTheGracePeriod()
    {
        _jobExecutor.AbandonWarningGracePeriod = TimeSpan.FromSeconds(5);

        var stopsSoon = Task.Delay(50);

        (await _jobExecutor.WarnIfStillRunningAsync(stopsSoon, "Job", Guid.CreateVersion7())).Should().BeFalse();
    }

    [Fact]
    public async Task WarnIfStillRunningAsync_ShouldWarn_WhenTheJobIsStillRunningAfterTheGracePeriod()
    {
        _jobExecutor.AbandonWarningGracePeriod = TimeSpan.FromMilliseconds(50);

        var neverStops = new TaskCompletionSource().Task;

        (await _jobExecutor.WarnIfStillRunningAsync(neverStops, "Job", Guid.CreateVersion7())).Should().BeTrue();
    }

    [Fact]
    public async Task ExecuteAsync_ShouldReportCancelled_WhenAJobStopsShortlyAfterItsTokenFires()
    {
        var workerOptions = new WorkerOptions { WorkerId = "test-worker" };
        workerOptions.RegenerateInstanceId();

        var mockJob = new Mock<IAsyncJob>();
        mockJob.Setup(x => x.ExecuteAsync(It.IsAny<IJobContext>()))
               .Returns<IJobContext>(async context =>
               {
                   // Honors the token, but needs a moment to wind down.
                   try
                   {
                       await Task.Delay(Timeout.Infinite, context.CancellationToken);
                   }
                   catch (OperationCanceledException)
                   {
                       await Task.Delay(20);
                       throw;
                   }
               });

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var result = await _jobExecutor.ExecuteAsync(mockJob.Object, CreateScheduledJob(Guid.CreateVersion7(), "SlowStop"), Guid.CreateVersion7(), null, workerOptions, new JobConsumerConfig { ExecutionTimeoutSeconds = 60 }, cts.Token);

        result.Status.Should().Be(JobOccurrenceStatus.Cancelled);
    }

    private static ScheduledJob CreateScheduledJob(Guid jobId, string jobNameInWorker) => new()
    {
        Id = jobId,
        JobNameInWorker = jobNameInWorker,
        DisplayName = $"Test {jobNameInWorker}",
        Description = "Test job for unit testing",
        IsActive = true,
        ExecuteAt = DateTime.UtcNow,
        JobData = "{}"
    };
}
