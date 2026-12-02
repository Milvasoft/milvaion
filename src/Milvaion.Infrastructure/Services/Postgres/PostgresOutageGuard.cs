using Microsoft.Extensions.Logging;
using Milvaion.Infrastructure.Services.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Runtime.CompilerServices;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Gives the PostgreSQL stores the outage behaviour of the Redis services: a failed operation is logged and answered with a
/// fallback, and after repeated failures operations are answered at once for a while instead of each waiting for a connection.
/// </summary>
public class PostgresOutageGuard(ILoggerFactory loggerFactory, TimeProvider timeProvider = null)
{
    private const int _failureThreshold = 5;

    private static readonly TimeSpan _openTimeout = TimeSpan.FromSeconds(30);

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresOutageGuard>();
    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;
    private readonly Lock _lock = new();
    private int _consecutiveFailures;
    private DateTimeOffset _openUntil = DateTimeOffset.MinValue;

    /// <summary>
    /// Runs an operation, or returns <paramref name="fallback"/> when the database is unavailable. Other errors are thrown.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<Task<T>> operation, T fallback = default, [CallerMemberName] string operationName = null)
    {
        lock (_lock)
        {
            if (_timeProvider.GetUtcNow() < _openUntil)
            {
                _logger.Warning("PostgreSQL coordination is unavailable. Using the fallback for {Operation}.", operationName);

                return fallback;
            }
        }

        try
        {
            var result = await operation();

            lock (_lock)
            {
                if (_consecutiveFailures > 0)
                    _logger.Information("PostgreSQL coordination recovered after {Failures} failure(s)", _consecutiveFailures);

                _consecutiveFailures = 0;
            }

            return result;
        }
        catch (Exception ex) when (CoordinationOutage.IsOutage(ex))
        {
            lock (_lock)
            {
                _consecutiveFailures++;

                _logger.Error(ex, "PostgreSQL coordination operation failed: {Operation}, Consecutive failures: {Failures}/{Threshold}", operationName, _consecutiveFailures, _failureThreshold);

                // Past the threshold every further failure (the probe after a pause included) starts a new pause.
                if (_consecutiveFailures >= _failureThreshold && _timeProvider.GetUtcNow() >= _openUntil)
                {
                    _openUntil = _timeProvider.GetUtcNow() + _openTimeout;

                    _logger.Fatal("PostgreSQL coordination paused after {Failures} consecutive failures. Trying again in {Timeout}s.", _consecutiveFailures, _openTimeout.TotalSeconds);
                }
            }

            return fallback;
        }
    }

    /// <summary>
    /// Runs an operation without a result; does nothing when the database is unavailable.
    /// </summary>
    public Task RunAsync(Func<Task> operation, [CallerMemberName] string operationName = null) => RunAsync(async () =>
    {
        await operation();

        return true;
    }, false, operationName);
}
