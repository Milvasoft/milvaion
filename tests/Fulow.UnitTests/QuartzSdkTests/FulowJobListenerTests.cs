using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using Milvasoft.Fulow.Sdk.Worker.Options;
using Milvasoft.Fulow.Sdk.Worker.Quartz.Listeners;
using Milvasoft.Fulow.Sdk.Worker.Quartz.Services;
using Moq;
using Quartz;

namespace Fulow.UnitTests.QuartzSdkTests;

[Trait("Quartz SDK Unit Tests", "FulowJobListener unit tests.")]
public class FulowJobListenerTests
{
    private readonly Mock<IExternalJobPublisher> _publisherMock;
    private readonly Mock<ILoggerFactory> _loggerFactoryMock;
    private readonly FulowJobListener _listener;

    public FulowJobListenerTests()
    {
        _publisherMock = new Mock<IExternalJobPublisher>();
        _loggerFactoryMock = new Mock<ILoggerFactory>();
        _loggerFactoryMock.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(new Mock<ILogger>().Object);

        var workerOptions = Options.Create(new WorkerOptions
        {
            WorkerId = "quartz-test-worker",
            ExternalScheduler = new FulowExternalSchedulerOptions
            {
                Source = "Quartz"
            }
        });

        _listener = new FulowJobListener(_publisherMock.Object, workerOptions, _loggerFactoryMock.Object);
    }

    [Fact]
    public void Name_ShouldReturnFulowJobListener() => _listener.Name.Should().Be("FulowJobListener");

    [Fact]
    public async Task JobToBeExecuted_ShouldPublishStartingEvent()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act
        await _listener.JobToBeExecuted(context);

        // Assert
        _publisherMock.Verify(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()), Times.Once);
        capturedMessage.Should().NotBeNull();
        capturedMessage.Status.Should().Be(JobOccurrenceStatus.Running);
        capturedMessage.EventType.Should().Be(ExternalOccurrenceEventType.Starting);
        capturedMessage.Source.Should().Be("Quartz");
        capturedMessage.WorkerId.Should().Be("quartz-test-worker");
        capturedMessage.ExternalJobId.Should().Contain("TestJob");
    }

    [Fact]
    public async Task JobToBeExecuted_ShouldStoreCorrelationIdInJobDataMap()
    {
        // Arrange
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act
        await _listener.JobToBeExecuted(context);

        // Assert
        context.MergedJobDataMap.GetString("Fulow_CorrelationId").Should().NotBeNullOrEmpty();
        context.MergedJobDataMap.GetString("Fulow_WorkerId").Should().Be("quartz-test-worker");
    }

    [Fact]
    public async Task JobWasExecuted_WithoutException_ShouldPublishCompletedStatus()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = Guid.CreateVersion7().ToString();

        // Act
        await _listener.JobWasExecuted(context, null);

        // Assert
        capturedMessage.Should().NotBeNull();
        capturedMessage.Status.Should().Be(JobOccurrenceStatus.Completed);
        capturedMessage.EventType.Should().Be(ExternalOccurrenceEventType.Completed);
        capturedMessage.Exception.Should().BeNull();
    }

    [Fact]
    public async Task JobWasExecuted_WithException_ShouldPublishFailedStatus()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = Guid.CreateVersion7().ToString();
        var jobException = new JobExecutionException("Test job failed");

        // Act
        await _listener.JobWasExecuted(context, jobException);

        // Assert
        capturedMessage.Should().NotBeNull();
        capturedMessage.Status.Should().Be(JobOccurrenceStatus.Failed);
        capturedMessage.Exception.Should().Contain("Test job failed");
    }

    [Fact]
    public async Task JobExecutionVetoed_ShouldPublishCancelledStatus()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act
        await _listener.JobExecutionVetoed(context);

        // Assert
        capturedMessage.Should().NotBeNull();
        capturedMessage.Status.Should().Be(JobOccurrenceStatus.Cancelled);
        capturedMessage.EventType.Should().Be(ExternalOccurrenceEventType.Vetoed);
        capturedMessage.Result.Should().Contain("vetoed");
    }

    [Fact]
    public Task JobToBeExecuted_ShouldNotThrow_WhenPublisherFails()
    {
        // Arrange
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("RabbitMQ connection failed"));

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act & Assert - should not throw
        var act = async () => await _listener.JobToBeExecuted(context);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public Task JobToBeExecuted_ShouldNotThrow_WhenPublisherIsNull()
    {
        // Arrange
        var workerOptions = Options.Create(new WorkerOptions
        {
            ExternalScheduler = new FulowExternalSchedulerOptions { Source = "Quartz" }
        });

        var listener = new FulowJobListener(null, workerOptions, _loggerFactoryMock.Object);
        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act & Assert
        var act = async () => await listener.JobToBeExecuted(context);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public Task JobWasExecuted_ShouldNotThrow_WhenPublisherFails()
    {
        // Arrange
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Connection lost"));

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = Guid.CreateVersion7().ToString();

        // Act & Assert
        var act = async () => await _listener.JobWasExecuted(context, null);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public Task JobWasExecuted_ShouldNotThrow_WhenPublisherIsNull()
    {
        // Arrange
        var listener = new FulowJobListener(null,
            Options.Create(new WorkerOptions { ExternalScheduler = new FulowExternalSchedulerOptions { Source = "Quartz" } }),
            _loggerFactoryMock.Object);
        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act & Assert
        var act = async () => await listener.JobWasExecuted(context, null);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public Task JobExecutionVetoed_ShouldNotThrow_WhenPublisherFails()
    {
        // Arrange
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Exception("Connection lost"));

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act & Assert
        var act = async () => await _listener.JobExecutionVetoed(context);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public Task JobExecutionVetoed_ShouldNotThrow_WhenPublisherIsNull()
    {
        // Arrange
        var listener = new FulowJobListener(null,
            Options.Create(new WorkerOptions { ExternalScheduler = new FulowExternalSchedulerOptions { Source = "Quartz" } }),
            _loggerFactoryMock.Object);
        var context = CreateJobExecutionContext("TestJob", "DEFAULT");

        // Act & Assert
        var act = async () => await listener.JobExecutionVetoed(context);
        return act.Should().NotThrowAsync();
    }

    [Fact]
    public async Task JobWasExecuted_ShouldGenerateNewCorrelationId_WhenInvalidGuidInDataMap()
    {
        // Arrange - Fulow_CorrelationId is present but not a valid GUID
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = "not-a-guid";

        // Act
        await _listener.JobWasExecuted(context, null);

        // Assert - Should generate a new CorrelationId since parse fails
        capturedMessage.Should().NotBeNull();
        capturedMessage.CorrelationId.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public async Task JobWasExecuted_WithException_ShouldHaveNullResult()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = Guid.CreateVersion7().ToString();

        // Act
        await _listener.JobWasExecuted(context, new JobExecutionException("fail"));

        // Assert
        capturedMessage.Result.Should().BeNull();
        capturedMessage.Exception.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task JobWasExecuted_WithoutException_ShouldHaveResultMessage()
    {
        // Arrange
        ExternalJobOccurrenceMessage capturedMessage = null;
        _publisherMock.Setup(x => x.PublishOccurrenceEventAsync(It.IsAny<ExternalJobOccurrenceMessage>(), It.IsAny<CancellationToken>()))
            .Callback<ExternalJobOccurrenceMessage, CancellationToken>((msg, _) => capturedMessage = msg)
            .Returns(Task.CompletedTask);

        var context = CreateJobExecutionContext("TestJob", "DEFAULT");
        context.MergedJobDataMap["Fulow_CorrelationId"] = Guid.CreateVersion7().ToString();

        // Act
        await _listener.JobWasExecuted(context, null);

        // Assert
        capturedMessage.Result.Should().Contain("completed successfully");
        capturedMessage.Exception.Should().BeNull();
        capturedMessage.DurationMs.Should().Be(1500);
    }

    private static IJobExecutionContext CreateJobExecutionContext(string jobName, string groupName)
    {
        var jobDetail = JobBuilder.Create<DummyQuartzJob>()
            .WithIdentity(jobName, groupName)
            .Build();

        var trigger = TriggerBuilder.Create()
            .WithIdentity($"{jobName}-trigger", groupName)
            .StartNow()
            .Build();

        var context = new Mock<IJobExecutionContext>();
        context.Setup(x => x.JobDetail).Returns(jobDetail);
        context.Setup(x => x.Trigger).Returns(trigger);
        context.Setup(x => x.FireInstanceId).Returns(Guid.CreateVersion7().ToString());
        context.Setup(x => x.ScheduledFireTimeUtc).Returns(DateTimeOffset.UtcNow);
        context.Setup(x => x.FireTimeUtc).Returns(DateTimeOffset.UtcNow);
        context.Setup(x => x.JobRunTime).Returns(TimeSpan.FromMilliseconds(1500));
        context.Setup(x => x.MergedJobDataMap).Returns([]);

        return context.Object;
    }

    private sealed class DummyQuartzJob : IJob
    {
        public Task Execute(IJobExecutionContext context) => Task.CompletedTask;
    }
}
