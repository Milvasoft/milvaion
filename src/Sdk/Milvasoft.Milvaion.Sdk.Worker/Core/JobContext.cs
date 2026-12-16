using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using System.Text.Json;

namespace Milvasoft.Milvaion.Sdk.Worker.Core;

/// <summary>
/// Implementation of IJobContext providing job execution environment.
/// </summary>
public class JobContext(Guid occurrenceId,
                        ScheduledJob job,
                        string workerId,
                        IMilvaLogger logger,
                        OutboxService outboxService,
                        JobConsumerConfig jobConsumerConfig,
                        CancellationToken cancellationToken) : IJobContext
{
    private readonly List<OccurrenceLog> _logs = [];
    private readonly Lock _logLock = new();
    private readonly OutboxService _outboxService = outboxService;

    /// <inheritdoc/>
    public Guid OccurrenceId { get; private set; } = occurrenceId;

    /// <inheritdoc/>
    public ScheduledJob Job { get; private set; } = job;

    /// <inheritdoc/>
    public string WorkerId { get; private set; } = workerId;

    /// <inheritdoc/>
    public CancellationToken CancellationToken { get; private set; } = cancellationToken;

    /// <inheritdoc/>
    public IMilvaLogger Logger { get; private set; } = logger;

    /// <inheritdoc/>
    public JobConsumerConfig ExecutorJobConsumerConfig { get; private set; } = jobConsumerConfig;

    /// <inheritdoc/>
    public IJobFiles Files { get; internal set; } = Worker.Files.UnavailableJobFiles.Instance;

    /// <inheritdoc/>
    public IJobKv Kv { get; internal set; } = Worker.KeyValue.UnavailableJobKv.Instance;

    /// <summary>
    /// The durable calls of this run.
    /// </summary>
    internal Worker.Durable.DurableRuntime DurableCalls { get; set; }

    /// <inheritdoc/>
    public Task<T> StepAsync<T>(string name, Func<CancellationToken, Task<T>> action) => Runtime.StepAsync(name, action, CancellationToken);

    /// <inheritdoc/>
    public Task StepAsync(string name, Func<CancellationToken, Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);

        return Runtime.StepAsync<object>(name, async ct =>
        {
            await action(ct);
            return null;
        }, CancellationToken);
    }

    /// <inheritdoc/>
    public Task SleepAsync(TimeSpan duration) => Runtime.SleepAsync(duration, CancellationToken);

    /// <inheritdoc/>
    public Task<Worker.Durable.DurableEvent> WaitForEventAsync(string eventName, TimeSpan timeout, string correlation = null) => Runtime.WaitForEventAsync(eventName, timeout, correlation, CancellationToken);

    private Worker.Durable.DurableRuntime Runtime => DurableCalls ??= new Worker.Durable.DurableRuntime(null);

    /// <summary>
    /// Reconfigures the job context with new timeout and cancellation token.
    /// </summary>
    /// <param name="jobConsumerConfig"></param>
    /// <param name="cancellationToken"></param>
    public void ReconfigureTimeout(JobConsumerConfig jobConsumerConfig, CancellationToken cancellationToken)
    {
        CancellationToken = cancellationToken;
        ExecutorJobConsumerConfig = jobConsumerConfig;
    }

    /// <inheritdoc/>
    public T GetData<T>() where T : class
    {
        if (string.IsNullOrEmpty(Job?.JobData))
            return default;

        try
        {
            return JsonSerializer.Deserialize<T>(Job.JobData, ConstantJsonOptions.JobData);
        }
        catch (JsonException ex)
        {
            Logger?.Warning(ex, "Failed to deserialize job data to {Type}: {Message}", typeof(T).Name, ex.Message);

            // The occurrence log is where the job's owner looks: without this the job only reports a null.
            LogWarning(DescribeReadError<T>(ex));

            return default;
        }
    }

    /// <inheritdoc/>
    public T GetRequiredData<T>() where T : class
    {
        if (string.IsNullOrWhiteSpace(Job?.JobData))
            throw new PermanentJobException($"{typeof(T).Name} is required but the job has no data.");

        T data;

        try
        {
            data = JsonSerializer.Deserialize<T>(Job.JobData, ConstantJsonOptions.JobData);
        }
        catch (JsonException ex)
        {
            var message = DescribeReadError<T>(ex);

            Logger?.Warning(ex, "Failed to deserialize job data to {Type}: {Message}", typeof(T).Name, ex.Message);
            LogError(message);

            throw new PermanentJobException(message, ex);
        }

        return data ?? throw new PermanentJobException($"{typeof(T).Name} is required but the job data was null.");
    }

    /// <inheritdoc/>
    public T GetDataOrNew<T>() where T : class, new()
        => string.IsNullOrWhiteSpace(Job?.JobData) ? new T() : GetRequiredData<T>();

    /// <summary>
    /// Turns a deserialization error into a sentence naming the type, the JSON path and the reason.
    /// </summary>
    private static string DescribeReadError<T>(JsonException ex)
    {
        // System.Text.Json messages already end with "Path: $.x | LineNumber: 0 | BytePositionInLine: 12."; the path
        // is added only when the message does not carry it.
        var path = !string.IsNullOrEmpty(ex.Path) && !ex.Message.Contains(ex.Path, StringComparison.Ordinal) ? $" (at {ex.Path})" : string.Empty;

        return $"The job data could not be read as {typeof(T).Name}{path}: {ex.Message}";
    }

    /// <inheritdoc/>
    public void Log(string message) => Log(LogLevel.Information, message);

    /// <inheritdoc/>
    public void Log(LogLevel level, string message, Dictionary<string, object> data = null, string category = "UserCode")
    {
        lock (_logLock)
        {
            var log = new OccurrenceLog
            {
                Timestamp = DateTime.UtcNow,
                Level = level.ToString(),
                Message = message,
                Category = category,
                Data = data
            };

            _logs.Add(log);

            if (ExecutorJobConsumerConfig?.LogUserFriendlyLogsViaLogger == true)
                if (Logger != null)
                {
                    switch (level)
                    {
                        case LogLevel.Error:
                            Logger.Error("[{Category}] {Message}", category, message);
                            break;
                        case LogLevel.Warning:
                            Logger.Warning("[{Category}] {Message}", category, message);
                            break;
                        case LogLevel.Information:
                            Logger.Information("[{Category}] {Message}", category, message);
                            break;
                        case LogLevel.Debug:
                            Logger.Debug("[{Category}] {Message}", category, message);
                            break;
                        default:
                            Logger.Information("[{Category}] {Message}", category, message);
                            break;
                    }
                }
                else
                {
                    Console.WriteLine($"[{level}] [{category}] {message}");
                }

            // Publish via OutboxService (fire-and-forget, failures are logged inside)
            _ = PublishLogViaOutboxAsync(log);
        }
    }

    /// <inheritdoc/>
    public void LogInformation(string message, Dictionary<string, object> data = null) => Log(LogLevel.Information, message, data);

    /// <inheritdoc/>
    public void LogWarning(string message, Dictionary<string, object> data = null) => Log(LogLevel.Warning, message, data);

    /// <inheritdoc/>
    public void LogError(string message, Exception ex = null, Dictionary<string, object> data = null)
    {
        var errorData = data ?? [];

        if (ex != null)
        {
            errorData["ExceptionType"] = ex.GetType().Name;
            errorData["StackTrace"] = ex.StackTrace;
            errorData["InnerException"] = ex.InnerException?.Message;
        }

        var log = new OccurrenceLog
        {
            Timestamp = DateTime.UtcNow,
            Level = "Error",
            Message = message,
            Category = "UserDefined",
            ExceptionType = ex?.GetType().Name,
            Data = errorData
        };

        lock (_logLock)
        {
            _logs.Add(log);
        }

        // Fire-and-forget, failures are logged inside
        _ = PublishLogViaOutboxAsync(log);

        if (ExecutorJobConsumerConfig?.LogUserFriendlyLogsViaLogger == true)
            Logger?.Error(ex, "[UserDefined] {Message}", message);
    }

    /// <summary>
    /// Publishes log via OutboxService (stores locally first, then syncs).
    /// </summary>
    private async Task PublishLogViaOutboxAsync(OccurrenceLog log)
    {
        try
        {
            if (_outboxService == null)
            {
                Logger?.Warning("OutboxService is NULL! Logs will not be persisted.");
                return;
            }

            // Not the job's token: the logs written when a job is cancelled or times out would be lost with it
            await _outboxService.PublishLogAsync(OccurrenceId, WorkerId, log, CancellationToken.None);
        }
        catch (Exception ex)
        {
            try
            {
                Logger?.Warning(ex, "Failed to publish log via outbox (non-critical): {Message}", ex.Message);
            }
            catch
            {
                Console.WriteLine($"[ERROR] Failed to publish log via outbox: {ex.Message}");
            }
        }
    }

    /// <inheritdoc/>
    public List<OccurrenceLog> GetLogs()
    {
        lock (_logLock)
        {
            return [.. _logs];
        }
    }
}
