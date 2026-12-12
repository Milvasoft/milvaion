using FluentAssertions;
using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Worker.Core;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using Moq;

namespace Milvaion.UnitTests.WorkerSdkTests;

[Trait("SDK Unit Tests", "JobContext unit tests.")]
public class JobContextTests
{
    private readonly Mock<IMilvaLogger> _loggerMock;
    private readonly Mock<OutboxService> _outboxServiceMock;
    private readonly ScheduledJob _scheduledJob;
    private readonly JobConsumerConfig _jobConsumerConfig;
    private readonly Guid _correlationId;
    private readonly string _workerId;

    public JobContextTests()
    {
        _loggerMock = new Mock<IMilvaLogger>();
        _outboxServiceMock = new Mock<OutboxService>(MockBehavior.Loose, null, null, null, null, null);
        _correlationId = Guid.CreateVersion7();
        _workerId = "test-worker";

        _scheduledJob = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            DisplayName = "Test Job",
            Description = "Test job for unit testing",
            IsActive = true,
            ExecuteAt = DateTime.UtcNow,
            JobData = "{\"key\": \"value\"}"
        };

        _jobConsumerConfig = new JobConsumerConfig
        {
            ExecutionTimeoutSeconds = 60,
            MaxRetries = 3,
            LogUserFriendlyLogsViaLogger = false
        };
    }

    [Fact]
    public void Constructor_ShouldInitializePropertiesCorrectly()
    {
        // Act
        var context = new JobContext(
            _correlationId,
            _scheduledJob,
            _workerId,
            _loggerMock.Object,
            _outboxServiceMock.Object,
            _jobConsumerConfig,
            CancellationToken.None);

        // Assert
        context.OccurrenceId.Should().Be(_correlationId);
        context.Job.Should().Be(_scheduledJob);
        context.WorkerId.Should().Be(_workerId);
        context.Logger.Should().Be(_loggerMock.Object);
        context.ExecutorJobConsumerConfig.Should().Be(_jobConsumerConfig);
        context.CancellationToken.Should().Be(CancellationToken.None);
    }

    [Fact]
    public void LogInformation_ShouldAddLogToCollection()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.LogInformation("Test information message");

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Level.Should().Be("Information");
        logs[0].Message.Should().Be("Test information message");
        logs[0].Category.Should().Be("UserCode");
    }

    [Fact]
    public void LogWarning_ShouldAddLogToCollection()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.LogWarning("Test warning message");

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Level.Should().Be("Warning");
        logs[0].Message.Should().Be("Test warning message");
    }

    [Fact]
    public void LogError_ShouldAddLogWithExceptionDetails()
    {
        // Arrange
        var context = CreateJobContext();
        var exception = new InvalidOperationException("Test exception");

        // Act
        context.LogError("Test error message", exception);

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Level.Should().Be("Error");
        logs[0].Message.Should().Be("Test error message");
        logs[0].ExceptionType.Should().Be("InvalidOperationException");
        logs[0].Data.Should().ContainKey("ExceptionType");
        logs[0].Data.Should().ContainKey("StackTrace");
    }

    [Fact]
    public void LogError_ShouldAddLog_WithoutException()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.LogError("Test error without exception");

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Level.Should().Be("Error");
        logs[0].Message.Should().Be("Test error without exception");
        logs[0].ExceptionType.Should().BeNull();
    }

    [Fact]
    public void Log_ShouldAddLogWithCustomCategory()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.Log(LogLevel.Information, "Test message", category: "CustomCategory");

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Category.Should().Be("CustomCategory");
    }

    [Fact]
    public void Log_ShouldAddLogWithData()
    {
        // Arrange
        var context = CreateJobContext();
        var data = new Dictionary<string, object>
        {
            ["key1"] = "value1",
            ["key2"] = 123
        };

        // Act
        context.Log(LogLevel.Debug, "Test message with data", data);

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Data.Should().NotBeNull();
        logs[0].Data.Should().ContainKey("key1");
        logs[0].Data["key1"].Should().Be("value1");
    }

    [Fact]
    public void GetLogs_ShouldReturnCopyOfLogs()
    {
        // Arrange
        var context = CreateJobContext();
        context.LogInformation("Log 1");
        context.LogWarning("Log 2");

        // Act
        var logs1 = context.GetLogs();
        var logs2 = context.GetLogs();

        // Assert
        logs1.Should().HaveCount(2);
        logs2.Should().HaveCount(2);
        logs1.Should().NotBeSameAs(logs2); // Should be different list instances
    }

    [Fact]
    public void MultipleLogs_ShouldBeAddedInOrder()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.LogInformation("First");
        context.LogWarning("Second");
        context.LogError("Third");

        // Assert
        var logs = context.GetLogs();
        logs.Should().HaveCount(3);
        logs[0].Message.Should().Be("First");
        logs[1].Message.Should().Be("Second");
        logs[2].Message.Should().Be("Third");
    }

    [Fact]
    public void ReconfigureTimeout_ShouldUpdateCancellationTokenAndConfig()
    {
        // Arrange
        var context = CreateJobContext();
        var newCts = new CancellationTokenSource();
        var newConfig = new JobConsumerConfig { ExecutionTimeoutSeconds = 120 };

        // Act
        context.ReconfigureTimeout(newConfig, newCts.Token);

        // Assert
        context.CancellationToken.Should().Be(newCts.Token);
        context.ExecutorJobConsumerConfig.Should().Be(newConfig);
        context.ExecutorJobConsumerConfig.ExecutionTimeoutSeconds.Should().Be(120);
    }

    [Fact]
    public void Log_ShouldSetTimestampToUtcNow()
    {
        // Arrange
        var context = CreateJobContext();
        var beforeLog = DateTime.UtcNow;

        // Act
        context.LogInformation("Test message");

        // Assert
        var logs = context.GetLogs();
        var afterLog = DateTime.UtcNow;
        logs[0].Timestamp.Should().BeOnOrAfter(beforeLog);
        logs[0].Timestamp.Should().BeOnOrBefore(afterLog);
    }

    [Fact]
    public void LogError_ShouldIncludeInnerExceptionMessage()
    {
        // Arrange
        var context = CreateJobContext();
        var innerException = new ArgumentException("Inner error");
        var outerException = new InvalidOperationException("Outer error", innerException);

        // Act
        context.LogError("Error with inner exception", outerException);

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Data.Should().ContainKey("InnerException");
        logs[0].Data["InnerException"].Should().Be("Inner error");
    }

    [Fact]
    public void Context_ShouldProvideAccessToScheduledJobProperties()
    {
        // Arrange & Act
        var context = CreateJobContext();

        // Assert
        context.Job.JobNameInWorker.Should().Be("TestJob");
        context.Job.DisplayName.Should().Be("Test Job");
        context.Job.JobData.Should().Be("{\"key\": \"value\"}");
        context.Job.IsActive.Should().BeTrue();
    }

    [Fact]
    public void Log_ShouldNotThrow_WhenJobConsumerConfigIsMissing()
    {
        // Arrange
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, null, CancellationToken.None);

        // Act & Assert
        context.Invoking(c => c.Log("message")).Should().NotThrow();
        context.Invoking(c => c.LogError("error")).Should().NotThrow();
    }

    [Fact]
    public void LogUserFriendlyLogsViaLogger_ShouldNotLogToLogger_WhenDisabled()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = false };
        var context = new JobContext(
            _correlationId,
            _scheduledJob,
            _workerId,
            _loggerMock.Object,
            _outboxServiceMock.Object,
            config,
            CancellationToken.None);

        // Act
        context.LogInformation("Test message");

        // Assert
        _loggerMock.Verify(x => x.Information(It.IsAny<string>(), It.IsAny<object[]>()), Times.Never);
    }

    [Fact]
    public void LogUserFriendlyLogsViaLogger_ShouldLogToLogger_WhenEnabled()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(
            _correlationId,
            _scheduledJob,
            _workerId,
            _loggerMock.Object,
            _outboxServiceMock.Object,
            config,
            CancellationToken.None);

        // Act
        context.LogInformation("Test message");

        // Assert
        _loggerMock.Verify(x => x.Information(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    #region GetData<T>

    [Fact]
    public void GetData_WithValidJson_ShouldDeserializeCorrectly()
    {
        // Arrange
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            JobData = """{"Name": "test", "Count": 42}"""
        };

        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert
        data.Should().NotBeNull();
        data.Name.Should().Be("test");
        data.Count.Should().Be(42);
    }

    [Fact]
    public void GetData_WithNullJobData_ShouldReturnDefault()
    {
        // Arrange
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            JobData = null
        };

        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert
        data.Should().BeNull();
    }

    [Fact]
    public void GetData_WithEmptyJobData_ShouldReturnDefault()
    {
        // Arrange
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            JobData = ""
        };

        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert
        data.Should().BeNull();
    }

    [Fact]
    public void GetData_WithInvalidJson_ShouldReturnDefault_AndLogWarningToTheWorkerAndTheOccurrence()
    {
        // Arrange
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            JobData = "not-valid-json{{"
        };

        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert: third-party workers still get null, and the reason reaches the occurrence log
        data.Should().BeNull();
        _loggerMock.Verify(x => x.Warning(It.IsAny<Exception>(), It.Is<string>(m => m.StartsWith("Failed to deserialize")), It.IsAny<object[]>()), Times.Once);
        context.GetLogs().Should().ContainSingle(l => l.Level == "Warning" && l.Message.Contains(nameof(TestJobData)));
    }

    [Fact]
    public void GetData_WithAValueOfTheWrongType_ShouldLogTheJsonPathToTheOccurrence()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "TestJob", JobData = """{"Arguments": ["a", 1]}""" };
        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        context.GetData<ArgumentsJobData>().Should().BeNull();

        context.GetLogs().Should().ContainSingle().Which.Message.Should().Contain("$.Arguments[1]");
    }

    [Fact]
    public void GetRequiredData_WithValidJson_ShouldDeserialize()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "TestJob", JobData = """{"name": "x", "count": 3}""" };
        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        var data = context.GetRequiredData<TestJobData>();

        data.Name.Should().Be("x");
        data.Count.Should().Be(3);
        context.GetLogs().Should().BeEmpty();
    }

    [Fact]
    public void GetRequiredData_WithAValueOfTheWrongType_ShouldThrowPermanentJobException_WithTheJsonPath()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "TestJob", JobData = """{"Arguments": ["a", 1]}""" };
        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        var act = () => context.GetRequiredData<ArgumentsJobData>();

        act.Should().Throw<Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException>()
           .WithMessage("*ArgumentsJobData*$.Arguments[1]*")
           .WithInnerException<System.Text.Json.JsonException>();

        context.GetLogs().Should().ContainSingle(l => l.Level == "Error" && l.Message.Contains("$.Arguments[1]"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("null")]
    public void GetRequiredData_WithoutData_ShouldThrowPermanentJobException(string jobData)
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "TestJob", JobData = jobData };
        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        var act = () => context.GetRequiredData<TestJobData>();

        act.Should().Throw<Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException>().WithMessage("*TestJobData is required*");
    }

    [Fact]
    public void GetDataOrNew_ShouldGiveDefaults_OnlyWhenThereIsNoData()
    {
        var empty = new JobContext(_correlationId, new ScheduledJob { JobData = "" }, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);
        var broken = new JobContext(_correlationId, new ScheduledJob { JobData = """{"Count": "many"}""" }, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        empty.GetDataOrNew<TestJobData>().Should().NotBeNull();

        var act = () => broken.GetDataOrNew<TestJobData>();

        act.Should().Throw<Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException>().WithMessage("*$.Count*");
    }

    [Fact]
    public void GetRequiredData_ThroughTheInterface_ShouldUseTheContextsImplementation()
    {
        Milvasoft.Milvaion.Sdk.Worker.Abstractions.IJobContext context = new JobContext(_correlationId, new ScheduledJob { JobData = """{"Count": "many"}""" }, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        var act = () => context.GetRequiredData<TestJobData>();

        // The default interface member would say "was null"; JobContext gives the reason.
        act.Should().Throw<Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException>().WithMessage("*$.Count*");
    }

    [Theory]
    [InlineData("""{"Priority": "High"}""", TestPriority.High)]
    [InlineData("""{"Priority": "high"}""", TestPriority.High)]
    [InlineData("""{"Priority": 1}""", TestPriority.Normal)]
    public void GetData_ShouldReadEnumsByNameOrNumber(string jobData, TestPriority expected)
    {
        var context = new JobContext(_correlationId, new ScheduledJob { JobData = jobData }, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        context.GetRequiredData<EnumJobData>().Priority.Should().Be(expected);
    }

    [Fact]
    public void GetData_WithNullJob_ShouldReturnDefault()
    {
        // Arrange
        var context = new JobContext(_correlationId, null, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert
        data.Should().BeNull();
    }

    [Fact]
    public void GetData_CaseInsensitive_ShouldDeserializeCorrectly()
    {
        // Arrange
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            JobNameInWorker = "TestJob",
            JobData = """{"name": "lower", "count": 99}"""
        };

        var context = new JobContext(_correlationId, job, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

        // Act
        var data = context.GetData<TestJobData>();

        // Assert
        data.Should().NotBeNull();
        data.Name.Should().Be("lower");
        data.Count.Should().Be(99);
    }

    #endregion

    #region Log method - LogLevel routing via Logger

    [Fact]
    public void Log_WithErrorLevel_WhenLogViaLoggerEnabled_ShouldCallLoggerError()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, config, CancellationToken.None);

        // Act
        context.Log(LogLevel.Error, "Error message");

        // Assert
        _loggerMock.Verify(x => x.Error(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Log_WithWarningLevel_WhenLogViaLoggerEnabled_ShouldCallLoggerWarning()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, config, CancellationToken.None);

        // Act
        context.Log(LogLevel.Warning, "Warning message");

        // Assert
        _loggerMock.Verify(x => x.Warning(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Log_WithDebugLevel_WhenLogViaLoggerEnabled_ShouldCallLoggerDebug()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, config, CancellationToken.None);

        // Act
        context.Log(LogLevel.Debug, "Debug message");

        // Assert
        _loggerMock.Verify(x => x.Debug(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Log_WithDefaultLevel_WhenLogViaLoggerEnabled_ShouldCallLoggerInformation()
    {
        // Arrange — Trace is not explicitly handled, should fall to default case (Information)
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, config, CancellationToken.None);

        // Act
        context.Log(LogLevel.Trace, "Trace message");

        // Assert — default case calls Information
        _loggerMock.Verify(x => x.Information(It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void Log_WithNullLogger_WhenLogViaLoggerEnabled_ShouldNotThrow()
    {
        // Arrange — Logger is null, LogUserFriendlyLogsViaLogger is true
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, null, _outboxServiceMock.Object, config, CancellationToken.None);

        // Act & Assert — should write to Console.WriteLine instead of throwing
        var act = () => context.Log(LogLevel.Information, "Should not throw");
        act.Should().NotThrow();

        // Verify log was still added
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Message.Should().Be("Should not throw");
    }

    [Fact]
    public void LogError_WhenLogViaLoggerEnabled_ShouldCallLoggerError()
    {
        // Arrange
        var config = new JobConsumerConfig { LogUserFriendlyLogsViaLogger = true };
        var context = new JobContext(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, config, CancellationToken.None);
        var exception = new InvalidOperationException("Test error");

        // Act
        context.LogError("Error occurred", exception);

        // Assert
        _loggerMock.Verify(x => x.Error(It.IsAny<Exception>(), It.IsAny<string>(), It.IsAny<object[]>()), Times.Once);
    }

    [Fact]
    public void LogError_WithData_ShouldMergeExceptionInfoIntoData()
    {
        // Arrange
        var context = CreateJobContext();
        var exception = new InvalidOperationException("Test error");
        var data = new Dictionary<string, object> { ["CustomKey"] = "CustomValue" };

        // Act
        context.LogError("Error with custom data", exception, data);

        // Assert
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Data.Should().ContainKey("CustomKey");
        logs[0].Data["CustomKey"].Should().Be("CustomValue");
        logs[0].Data.Should().ContainKey("ExceptionType");
        logs[0].Data["ExceptionType"].Should().Be("InvalidOperationException");
    }

    [Fact]
    public void Log_WithNoMessage_ShouldAddLogEntry()
    {
        // Arrange
        var context = CreateJobContext();

        // Act
        context.Log("Simple message");

        // Assert — Log(string) should use Information level
        var logs = context.GetLogs();
        logs.Should().ContainSingle();
        logs[0].Level.Should().Be("Information");
        logs[0].Message.Should().Be("Simple message");
    }

    #endregion

    private JobContext CreateJobContext() => new(_correlationId, _scheduledJob, _workerId, _loggerMock.Object, _outboxServiceMock.Object, _jobConsumerConfig, CancellationToken.None);

    private class TestJobData
    {
        public string Name { get; set; }
        public int Count { get; set; }
    }

    private class ArgumentsJobData
    {
        public List<string> Arguments { get; set; }
    }

    public enum TestPriority
    {
        Low,
        Normal,
        High
    }

    private class EnumJobData
    {
        // No [JsonConverter]: the SDK's job data options read the name the schema lists.
        public TestPriority Priority { get; set; }
    }
}
