using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Options;

namespace Milvasoft.Milvaion.Sdk.Worker.Abstractions;

/// <summary>
/// Provides context and utilities for job execution.
/// </summary>
public interface IJobContext
{
    /// <summary>
    /// Unique identifier for this specific job execution (Occurrence.Id in database).
    /// </summary>
    Guid OccurrenceId { get; }

    /// <summary>
    /// Parent scheduled job definition.
    /// </summary>
    ScheduledJob Job { get; }

    /// <summary>
    /// Worker identifier executing this job.
    /// </summary>
    string WorkerId { get; }

    /// <summary>
    /// Cancellation token for graceful shutdown or job cancellation.
    /// </summary>
    CancellationToken CancellationToken { get; }

    /// <summary>
    /// Logger instance for writing logs (automatically captured and sent to producer).
    /// </summary>
    IMilvaLogger Logger { get; }

    /// <summary>
    /// Executor job consumer configuration.
    /// </summary>
    JobConsumerConfig ExecutorJobConsumerConfig { get; }

    /// <summary>
    /// Deserializes and returns the job data as the specified type.
    /// Uses the Job.JobData JSON string.
    /// </summary>
    /// <typeparam name="T">The type to deserialize to</typeparam>
    /// <returns>Deserialized job data, or default when the data is empty or cannot be read. A read error is written to
    /// the occurrence log as a warning.</returns>
    T GetData<T>() where T : class;

    /// <summary>
    /// Deserializes the job data as <typeparamref name="T"/> and fails the job without retries when it cannot.
    /// Unlike <see cref="GetData{T}"/>, the reason (for example the JSON path and value that could not be converted)
    /// becomes the job's error instead of a null.
    /// </summary>
    /// <typeparam name="T">The type to deserialize to</typeparam>
    /// <returns>The deserialized job data, never null.</returns>
    /// <exception cref="Exceptions.PermanentJobException">The data is empty, null or cannot be read as <typeparamref name="T"/>.</exception>
    T GetRequiredData<T>() where T : class
        => GetData<T>() ?? throw new Exceptions.PermanentJobException($"{typeof(T).Name} is required but was null.");

    /// <summary>
    /// Returns a new <typeparamref name="T"/> when the job has no data, and otherwise behaves like
    /// <see cref="GetRequiredData{T}"/>: data that cannot be read fails the job instead of falling back to defaults.
    /// </summary>
    /// <typeparam name="T">The type to deserialize to</typeparam>
    T GetDataOrNew<T>() where T : class, new()
        => string.IsNullOrWhiteSpace(Job?.JobData) ? new T() : GetRequiredData<T>();

    /// <summary>
    /// Shorthand for logging information without structured data.
    /// </summary>
    void Log(string message);

    /// <summary>
    /// User friendly log. Logs a message with specified level and optional data.
    /// Automatically appended to job occurrence logs.
    /// </summary>
    /// <param name="level">Log level (Information, Warning, Error, etc.)</param>
    /// <param name="message">Log message</param>
    /// <param name="data">Optional structured data</param>
    /// <param name="category">Optional log category</param>
    void Log(LogLevel level, string message, Dictionary<string, object> data = null, string category = "UserCode");

    /// <summary>
    /// User friendly log. Shorthand for logging information.
    /// </summary>
    void LogInformation(string message, Dictionary<string, object> data = null);

    /// <summary>
    /// User friendly log. Shorthand for logging warnings.
    /// </summary>
    void LogWarning(string message, Dictionary<string, object> data = null);

    /// <summary>
    /// User friendly log. Shorthand for logging errors.
    /// </summary>
    void LogError(string message, Exception ex = null, Dictionary<string, object> data = null);

    /// <summary>
    /// Gets all logs collected during job execution.
    /// </summary>
    List<OccurrenceLog> GetLogs();

    /// <summary>
    /// Files: upload what the job produces and download what its job data references (<c>milvaion://</c> refs).
    /// Contexts that do not support files throw on use.
    /// </summary>
    IJobFiles Files => Worker.Files.UnavailableJobFiles.Instance;

    /// <summary>
    /// The key/value store of the job's project: state kept between runs (watermarks, last ids, counters).
    /// Contexts without access to the API throw on use.
    /// </summary>
    IJobKv Kv => Worker.KeyValue.UnavailableJobKv.Instance;

    /// <summary>
    /// Runs <paramref name="action"/> once for this occurrence and records its result. When the occurrence is resumed after
    /// <see cref="SleepAsync"/> or <see cref="WaitForEventAsync"/>, the job runs from the start again and this call returns
    /// the recorded result instead of running the action.
    /// </summary>
    /// <remarks>
    /// Durable calls are matched by their order: the code between them must take the same path on every run. Await each
    /// call before the next one. The result is stored as JSON, at most 256 KB.
    /// </remarks>
    /// <param name="name">A name for the step, the same on every run.</param>
    /// <param name="action">The work. It gets the job's cancellation token.</param>
    Task<T> StepAsync<T>(string name, Func<CancellationToken, Task<T>> action)
        => throw new NotSupportedException("This job context does not support durable execution.");

    /// <inheritdoc cref="StepAsync{T}(string, Func{CancellationToken, Task{T}})"/>
    Task StepAsync(string name, Func<CancellationToken, Task> action)
        => StepAsync<object>(name, async ct =>
        {
            await action(ct);
            return null;
        });

    /// <summary>
    /// Waits for <paramref name="duration"/>. Up to 10 seconds the worker waits itself; a longer sleep suspends the
    /// occurrence and frees the worker, and Milvaion resumes it when the time is up.
    /// </summary>
    Task SleepAsync(TimeSpan duration)
        => throw new NotSupportedException("This job context does not support durable execution.");

    /// <summary>
    /// Suspends the occurrence until an event named <paramref name="eventName"/> arrives (POST /api/v1/workflows/events,
    /// the send_workflow_event tool, or the occurrence page), or until <paramref name="timeout"/> passes.
    /// </summary>
    /// <param name="eventName">The event name.</param>
    /// <param name="timeout">How long to wait at most.</param>
    /// <param name="correlation">Only an event with this correlation counts. Null takes any.</param>
    /// <returns>The event, or one with <see cref="Durable.DurableEvent.Received"/> false when the wait timed out.</returns>
    Task<Durable.DurableEvent> WaitForEventAsync(string eventName, TimeSpan timeout, string correlation = null)
        => throw new NotSupportedException("This job context does not support durable execution.");
}
