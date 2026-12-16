using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.Core;

/// <summary>
/// Executes jobs with error handling, metrics collection, and logging.
/// </summary>
public class JobExecutor(ILoggerFactory loggerFactory)
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<IMilvaLogger>();

    /// <summary>
    /// How long a cancelled body may take to stop before the worker logs that it was left running in the background.
    /// </summary>
    internal TimeSpan AbandonWarningGracePeriod { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Logs that a cancelled job was left running, unless it stops within <see cref="AbandonWarningGracePeriod"/>.
    /// Returns whether it logged.
    /// </summary>
    internal async Task<bool> WarnIfStillRunningAsync(Task execution, string jobName, Guid correlationId)
    {
        try
        {
            if (await Task.WhenAny(execution, Task.Delay(AbandonWarningGracePeriod)) == execution)
                return false;

            _logger.Warning("Job {JobName} (OccurrenceId: {OccurrenceId}) did not stop within {GraceSeconds}s after it was cancelled. It is reported as stopped and left to run in the background.",
                            jobName, correlationId, AbandonWarningGracePeriod.TotalSeconds);

            return true;
        }
        catch (Exception)
        {
            // Logging must not fault a fire-and-forget task.
            return false;
        }
    }

    /// <summary>
    /// Executes a job with full error handling and metrics.
    /// </summary>
    /// <param name="job">The job instance to execute</param>
    /// <param name="scheduledJob">Scheduled job definition</param>
    /// <param name="correlationId">Correlation ID for tracing</param>
    /// <param name="outboxService">Outbox service for resilient logging</param>
    /// <param name="workerOptions">Interval for sending job heartbeats (0 to disable)</param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <param name="abandonToken">
    /// Cancellations after which a body that ignores its token is no longer waited for. When not set, any cancellation of
    /// <paramref name="cancellationToken"/> does. The job's own timeout always does. Callers leave a worker shutdown out of it,
    /// so running jobs finish before the worker stops.
    /// </param>
    /// <returns>Job execution result with metrics</returns>
    public async Task<JobExecutionResult> ExecuteAsync(IJobBase job,
                                                       ScheduledJob scheduledJob,
                                                       Guid correlationId,
                                                       OutboxService outboxService,
                                                       WorkerOptions workerOptions,
                                                       JobConsumerConfig executedJobConsumerConfig,
                                                       CancellationToken cancellationToken,
                                                       CancellationToken abandonToken = default)
    {

        // Timeout priority: ScheduledJob > JobConsumerConfig > WorkerOptions
        var timeoutSeconds = scheduledJob.ExecutionTimeoutSeconds  // 1. Job-specific
                             ?? executedJobConsumerConfig?.ExecutionTimeoutSeconds  // 2. Job-type (worker config)
                             ?? workerOptions.ExecutionTimeoutSeconds;  // 3. Global default

        var stopwatch = Stopwatch.StartNew();
        var startTime = DateTime.UtcNow;

        // Get job heartbeat interval from options
        var jobHeartbeatIntervalSeconds = workerOptions.Heartbeat?.JobHeartbeatIntervalSeconds ?? 60;

        // Create job context with OutboxService for resilient logging
        var context = new JobContext(correlationId, scheduledJob, workerOptions.InstanceId, _logger, outboxService, executedJobConsumerConfig, cancellationToken);

        // Files through the API, when the worker knows its address and key.
        if (Files.WorkerFilesClient.For(workerOptions) is { } filesClient)
            context.Files = new Files.JobFiles(filesClient, correlationId, workerOptions.InstanceId, () => scheduledJob.JobData);

        // The key/value store of the project, through the API as well.
        if (KeyValue.WorkerKvClient.For(workerOptions) is { } kvClient)
            context.Kv = kvClient;

        _logger.Debug("[DEBUG] JobExecutor creating context for job {JobName}", scheduledJob.JobNameInWorker);

        // Create timeout cancellation token source if timeout is configured
        CancellationTokenSource timeoutCts = null;
        CancellationTokenSource linkedCts = null;
        CancellationToken executionToken = cancellationToken;
        CancellationTokenSource heartbeatCts = null;
        Task heartbeatTask = null;

        // The run ends here and frees the worker; the occurrence waits for its timer or event without it.
        JobExecutionResult Suspended()
        {
            stopwatch.Stop();

            var report = context.DurableCalls.BuildReport();

            context.LogInformation(report.WaitSeq is { } waitSeq
                                       ? $"Suspended: waiting for event '{report.Checkpoints.Find(c => c.Seq == waitSeq)?.Name}' until {report.SuspendUntil:O}. The worker is free in the meantime."
                                       : $"Suspended: sleeping until {report.SuspendUntil:O}. The worker is free in the meantime.");

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Suspended,
                StartTime = startTime,
                EndTime = DateTime.UtcNow,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Durable = report,
                Logs = context.GetLogs()
            };
        }

        try
        {
            // Setup timeout if configured (executionTimeoutSeconds > 0)
            if (timeoutSeconds > 0)
                timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

            // The body's token has a source of its own, so a run that stops waiting for its body can cancel that token itself.
            linkedCts = timeoutCts != null
                ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token)
                : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            executionToken = linkedCts.Token;

            // Reconfigure context with timeout-aware cancellation token
            context.ReconfigureTimeout(executedJobConsumerConfig, executionToken);

            // Durable calls replay what earlier runs of a resumed occurrence recorded. Finished steps go to the API right away.
            context.DurableCalls = new Durable.DurableRuntime(scheduledJob.Durable,
                                                              outboxService == null ? null : (checkpoint, _) => PublishCheckpointAsync(outboxService, correlationId, scheduledJob.Id, workerOptions, checkpoint));

            // Start periodic heartbeat task if outbox service is available and interval is configured
            if (outboxService != null && jobHeartbeatIntervalSeconds > 0)
            {
                heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(executionToken);
                heartbeatTask = RunJobHeartbeatAsync(outboxService, correlationId, scheduledJob.Id, workerOptions.WorkerId, workerOptions.InstanceId, jobHeartbeatIntervalSeconds, heartbeatCts.Token);
            }

            // Execute the job with timeout-aware cancellation token. A body that ignores the token would otherwise hold the
            // occurrence Running until it returns by itself, so the wait ends when the token fires, whatever the body does.
            var execution = Task.Run(() => InvokeJobAsync(job, context).AsTask(), CancellationToken.None);
            string result;

            try
            {
                var stopWaiting = abandonToken.CanBeCanceled ? abandonToken : cancellationToken;

                using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(stopWaiting, timeoutCts?.Token ?? CancellationToken.None);

                result = await execution.WaitAsync(waitCts.Token);
            }
            catch (OperationCanceledException) when (!execution.IsCompleted)
            {
                // The wait can end inside the Cancel call that stops it, before that call reaches the body's token, and the run
                // then disposes the sources linking them. Cancel the body's token here, so the body is always told to stop.
                try
                {
                    linkedCts.Cancel();
                }
                catch (AggregateException ex)
                {
                    _logger.Warning(ex, "A cancellation callback of job {JobName} (OccurrenceId: {OccurrenceId}) failed", scheduledJob.JobNameInWorker, correlationId);
                }

                // Abandoned: it may still finish or fail later, and nothing waits for it.
                _ = execution.ContinueWith(t => _logger.Warning(t.Exception, "Job {JobName} (OccurrenceId: {OccurrenceId}) failed after it was abandoned", scheduledJob.JobNameInWorker, correlationId),
                                           CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

                // Most bodies stop a moment after their token fires; only one still running after the grace period was
                // really left behind. The run is reported now either way.
                _ = WarnIfStillRunningAsync(execution, scheduledJob.JobNameInWorker, correlationId);

                throw;
            }

            // A job that caught the suspension and returned is still suspended: its wait is not over.
            if (context.DurableCalls?.Suspension != null)
                return Suspended();

            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Completed,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Result = result ?? $"Job {scheduledJob.JobNameInWorker} completed successfully",
                Logs = context.GetLogs()
            };
        }
        catch (JobSuspendedException) when (context.DurableCalls?.Suspension != null)
        {
            return Suspended();
        }
        catch (OperationCanceledException) when (timeoutCts?.IsCancellationRequested == true)
        {
            // Job was cancelled due to timeout
            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            context.LogError($"Job execution exceeded timeout limit of {timeoutSeconds} seconds");

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.TimedOut,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Exception = $"Job execution exceeded maximum timeout of {timeoutSeconds} seconds ({stopwatch.ElapsedMilliseconds}ms elapsed)",
                Logs = context.GetLogs()
            };
        }
        catch (OperationCanceledException)
        {
            // Job was cancelled by user or system (not timeout)
            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            context.LogWarning("Job execution was cancelled");

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Cancelled,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                // Why it stopped is an error, not a result: workflow steps read Result as the step's output.
                Exception = "Job cancelled by user or system",
                Logs = context.GetLogs()
            };
        }
        catch (RetryAfterException ex)
        {
            // Asked to run again at a given time - no local retry, no DLQ; the server reruns workflow steps then
            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            context.LogWarning($"Job asked to be retried at {ex.RetryAt:O}: {ex.Message}");

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Failed,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Exception = FormatException(ex),
                RetryAfter = ex.RetryAt,
                Logs = context.GetLogs()
            };
        }
        catch (PermanentJobException ex)
        {
            // Permanent failure - should NOT be retried, go directly to DLQ
            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            context.LogError($"Permanent job failure (will not retry): {ex.Message}", ex);

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Failed,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Exception = FormatException(ex),
                IsPermanentFailure = true,
                Logs = context.GetLogs()
            };
        }
        catch (Exception ex)
        {
            stopwatch.Stop();

            var endTime = DateTime.UtcNow;

            context.LogError($"Job execution failed: {ex.Message}", ex);

            return new JobExecutionResult
            {
                CorrelationId = correlationId,
                JobId = scheduledJob.Id,
                WorkerId = workerOptions.InstanceId,
                Status = JobOccurrenceStatus.Failed,
                StartTime = startTime,
                EndTime = endTime,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Exception = FormatException(ex),
                IsPermanentFailure = false,
                Logs = context.GetLogs()
            };
        }
        finally
        {
            // Stop heartbeat task
            if (heartbeatCts != null)
            {
                await heartbeatCts.CancelAsync();
                heartbeatCts.Dispose();

                // Wait for heartbeat task to complete (with short timeout)
                if (heartbeatTask != null)
                {
                    try
                    {
                        await heartbeatTask.WaitAsync(TimeSpan.FromSeconds(2), CancellationToken.None);
                    }
                    catch (OperationCanceledException) { }
                    catch (TimeoutException) { }
                }
            }

            // Cleanup timeout resources
            timeoutCts?.Dispose();
            linkedCts?.Dispose();
        }
    }

    /// <summary>
    /// Sends a finished checkpoint with a Running status, through the outbox, so it survives a crash of the worker.
    /// </summary>
    private async Task PublishCheckpointAsync(OutboxService outboxService, Guid correlationId, Guid jobId, WorkerOptions workerOptions, DurableCheckpoint checkpoint)
    {
        try
        {
            using (DurableStatus.With(new DurableReport { Checkpoints = [checkpoint] }))
            {
                await outboxService.PublishStatusUpdateAsync(correlationId, jobId, workerOptions.WorkerId, workerOptions.InstanceId, JobOccurrenceStatus.Running, cancellationToken: CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            // The checkpoint also goes with the suspension or is recorded again on a replay.
            _logger.Warning(ex, "Could not report checkpoint {Seq} of occurrence {OccurrenceId}", checkpoint.Seq, correlationId);
        }
    }

    /// <summary>
    /// Runs periodic heartbeat for a job to prevent zombie detection.
    /// </summary>
    private async Task RunJobHeartbeatAsync(OutboxService outboxService,
                                            Guid correlationId,
                                            Guid jobId,
                                            string workerId,
                                            string instanceId,
                                            int intervalSeconds,
                                            CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), cancellationToken);

                await outboxService.PublishJobHeartbeatAsync(correlationId, jobId, workerId, instanceId, CancellationToken.None);

                _logger.Debug("Job heartbeat sent for CorrelationId {CorrelationId}", correlationId);
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when job completes
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "Job heartbeat task ended unexpectedly for CorrelationId {CorrelationId}", correlationId);
        }
    }

    /// <summary>
    /// Formats exception details for storage.
    /// </summary>
    private static string FormatException(Exception ex)
    {
        var formatted = $"Type: {ex.GetType().FullName}\n";

        formatted += $"Message: {ex.Message}\n";
        formatted += $"StackTrace: {ex.StackTrace}\n";

        if (ex.InnerException != null)
            formatted += $"\nInner Exception:\n{FormatException(ex.InnerException)}";

        return formatted;
    }

    private static async ValueTask<string> InvokeJobAsync(object jobInstance, JobContext context)
    {
        var type = jobInstance.GetType();

        if (type.CanAssignableTo(typeof(IAsyncJobWithResult<>)))
        {
            var asyncJobWithResultInterface = type.GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IAsyncJobWithResult<>));

            if (asyncJobWithResultInterface != null)
            {
                var executeMethod = asyncJobWithResultInterface.GetMethod("ExecuteAsync");
                var task = executeMethod!.Invoke(jobInstance, BindingFlags.DoNotWrapExceptions, null, [context], null) as Task;
                await task!;

                var resultProperty = task.GetType().GetProperty("Result");
                var result = resultProperty!.GetValue(task);

                if (result == null)
                    return null;

                return result is string str ? str : JsonSerializer.Serialize(result);
            }
        }

        if (jobInstance is IAsyncJob asyncJob)
        {
            await asyncJob.ExecuteAsync(context);
            return null;
        }

        if (type.CanAssignableTo(typeof(IJobWithResult<>)))
        {
            var jobWithResultInterface = type.GetInterfaces()
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IJobWithResult<>));

            if (jobWithResultInterface != null)
            {
                var executeMethod = jobWithResultInterface.GetMethod("Execute");

                // DoNotWrapExceptions keeps PermanentJobException and OperationCanceledException recognisable to the callers' catch blocks
                var result = await Task.Run(() => executeMethod!.Invoke(jobInstance, BindingFlags.DoNotWrapExceptions, null, [context], null), context.CancellationToken);

                if (result == null)
                    return null;

                return result is string str ? str : JsonSerializer.Serialize(result);
            }
        }

        if (jobInstance is IJob syncJob)
        {
            await Task.Run(() => syncJob.Execute(context), context.CancellationToken);
            return null;
        }

        throw new InvalidOperationException($"Unsupported job type: {jobInstance?.GetType().FullName}");
    }
}
