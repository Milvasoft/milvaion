using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.BackgroundServices;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowStepRetryTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(2, 1, true)]
    [InlineData(2, 2, false)]
    public void WithoutPolicy_ShouldUseTheRetriesOfTheWorkflow(int maxStepRetries, int retryCount, bool expected)
        => WorkflowStepRetry.ShouldRetry(null, maxStepRetries, retryCount, JobOccurrenceStatus.Failed, "error").Should().Be(expected);

    [Theory]
    [InlineData(1, 0, false)]
    [InlineData(3, 0, true)]
    [InlineData(3, 1, true)]
    [InlineData(3, 2, false)]
    public void WithPolicy_ShouldCountAttemptsAndIgnoreTheWorkflow(int maxAttempts, int retryCount, bool expected)
        => WorkflowStepRetry.ShouldRetry(new WorkflowStepPolicy { MaxAttempts = maxAttempts }, 10, retryCount, JobOccurrenceStatus.Failed, "error").Should().Be(expected);

    [Theory]
    [InlineData(JobOccurrenceStatus.TimedOut, null, true)]
    [InlineData(JobOccurrenceStatus.Unknown, null, true)]
    [InlineData(JobOccurrenceStatus.Failed, WorkflowStepRetry.PublishFailedError, true)]
    [InlineData(JobOccurrenceStatus.Failed, "Type: System.Exception", false)]
    public void RetryOnTransient_ShouldOnlyRetryTransientFailures(JobOccurrenceStatus status, string error, bool expected)
        => WorkflowStepRetry.ShouldRetry(new WorkflowStepPolicy { MaxAttempts = 3, RetryOn = WorkflowRetryOn.Transient }, 0, 0, status, error).Should().Be(expected);

    [Theory]
    [InlineData("[PERMANENT FAILURE] Type: X", true)]
    [InlineData("Type: Milvasoft.Milvaion.Sdk.Worker.Exceptions.PermanentJobException\r\nMessage: bad", true)]
    [InlineData("Type: milvaion.errors.PermanentJobError\nMessage: bad", true)]
    [InlineData("Type: System.Exception\nMessage: PermanentJobException ", false)]
    [InlineData("Max retries (3) exceeded. Original exception: Type: X", false)]
    [InlineData(null, false)]
    public void PermanentFailure_ShouldNeverBeRetried(string error, bool permanent)
    {
        WorkflowStepRetry.ShouldRetry(null, 5, 0, JobOccurrenceStatus.Failed, error).Should().Be(!permanent);
        WorkflowStepRetry.ShouldRetry(new WorkflowStepPolicy { MaxAttempts = 5 }, 0, 0, JobOccurrenceStatus.Failed, error).Should().Be(!permanent);
    }

    [Theory]
    [InlineData(WorkflowBackoff.Fixed, 10, null, 3, 10)]
    [InlineData(WorkflowBackoff.Exponential, 10, null, 0, 10)]
    [InlineData(WorkflowBackoff.Exponential, 10, null, 3, 80)]
    [InlineData(WorkflowBackoff.Exponential, 10, 25, 3, 25)]
    [InlineData(WorkflowBackoff.Exponential, 10, null, 99, WorkflowStepPolicy.MaxWaitSeconds)]
    [InlineData(WorkflowBackoff.Exponential, 0, null, 3, 0)]
    public void Backoff(WorkflowBackoff backoff, int seconds, int? max, int retryCount, int expected)
        => WorkflowStepRetry.GetBackoff(new WorkflowStepPolicy { Backoff = backoff, BackoffSeconds = seconds, MaxBackoffSeconds = max }, retryCount).Should().Be(TimeSpan.FromSeconds(expected));

    [Theory]
        [InlineData(0, 10)]
    [InlineData(1, 20)]
    [InlineData(3, 80)]
    [InlineData(10, 300)]
    public void Backoff_WithoutPolicy_ShouldGrowFromTenSecondsUpToFiveMinutes(int retryCount, int expected)
        => WorkflowStepRetry.GetBackoff(null, retryCount).Should().Be(TimeSpan.FromSeconds(expected));

    [Fact]
    public void Policy_ShouldBeStoredWithTheNamesOfTheContract()
    {
        var json = JsonSerializer.Serialize(new WorkflowStepPolicy { Backoff = WorkflowBackoff.Exponential, RetryOn = WorkflowRetryOn.Transient });

        json.Should().Contain("\"exponential\"").And.Contain("\"transient\"");
        JsonSerializer.Deserialize<WorkflowStepPolicy>(json).Backoff.Should().Be(WorkflowBackoff.Exponential);
    }

    [Fact]
    public void Dispatch_WithPolicy_ShouldTurnOffTheRetriesOfTheWorkerAndSetTheTimeLimit()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), ExecutionTimeoutSeconds = 300 };

        var withPolicy = WorkflowEngineService.CreateDispatchJob(job, new JobOccurrence(), "{}", new WorkflowStepPolicy { TimeoutSeconds = 30 });
        withPolicy.MaxWorkerRetries.Should().Be(0);
        withPolicy.ExecutionTimeoutSeconds.Should().Be(30);

        var withoutPolicy = WorkflowEngineService.CreateDispatchJob(job, new JobOccurrence(), "{}");
        withoutPolicy.MaxWorkerRetries.Should().BeNull();
        withoutPolicy.ExecutionTimeoutSeconds.Should().Be(300);
        JsonSerializer.Serialize(withoutPolicy).Should().NotContain("MaxWorkerRetries");
    }

    [Fact]
    public void Dispatch_WithMaxStepRetries_AndNoPolicy_ShouldTurnOffTheRetriesOfTheWorker()
    {
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), ExecutionTimeoutSeconds = 300 };

        // The engine's retries are the only ones: the worker's would multiply with them.
        var engineRetries = WorkflowEngineService.CreateDispatchJob(job, new JobOccurrence(), "{}", maxStepRetries: 2);
        engineRetries.MaxWorkerRetries.Should().Be(0);
        engineRetries.ExecutionTimeoutSeconds.Should().Be(300);

        WorkflowEngineService.CreateDispatchJob(job, new JobOccurrence(), "{}", maxStepRetries: 0).MaxWorkerRetries.Should().BeNull("the job keeps its own retries");
        WorkflowEngineService.CreateDispatchJob(job, new JobOccurrence(), "{}", new WorkflowStepPolicy(), maxStepRetries: 2).MaxWorkerRetries.Should().Be(0);
    }
}
