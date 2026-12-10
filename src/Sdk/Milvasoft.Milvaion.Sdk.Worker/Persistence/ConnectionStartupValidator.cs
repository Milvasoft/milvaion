using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using RabbitMQ.Client;
using StackExchange.Redis;

namespace Milvasoft.Milvaion.Sdk.Worker.Persistence;

/// <summary>
/// Validates RabbitMQ and Redis connectivity at startup.
/// If connections cannot be established within the configured timeout, throws to stop the host (fail-fast).
/// </summary>
/// <remarks>
/// Throwing alone does not guarantee that the process exits: when the exception escapes <c>Main</c> (plain
/// <c>await host.RunAsync()</c>) the runtime's unhandled-exception/abort path is taken, which was observed to
/// segfault or hang at ~100% CPU inside containers, so the container never restarted. On failure a watchdog is
/// therefore armed that force-terminates the process with a non-zero exit code after <see cref="ForcedExitGracePeriod"/>
/// unless it has exited by then (e.g. via <see cref="WorkerHostExtensions.RunMilvaionWorkerAsync"/>).
/// </remarks>
internal class ConnectionStartupValidator(IOptions<WorkerOptions> options,
                                          ILoggerFactory loggerFactory,
                                          IConnectionMultiplexer redis = null) : IHostedService
{
    /// <summary>
    /// Time given to the host to shut down and flush logs after a failed startup before the process is killed.
    /// </summary>
    internal static readonly TimeSpan ForcedExitGracePeriod = TimeSpan.FromSeconds(60);

    private readonly WorkerOptions _options = options.Value;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<ConnectionStartupValidator>();
    private readonly IConnectionMultiplexer _redis = redis;

    /// <summary>
    /// Arms the forced-exit watchdog. Replaceable for tests so the test host is not killed.
    /// </summary>
    internal Action<TimeSpan> ArmForcedExit { get; init; } = StartupFailureWatchdog.Arm;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var timeoutSeconds = _options.StartupConnectionTimeoutSeconds;

        if (timeoutSeconds <= 0)
        {
            _logger.Information("Startup connection validation is disabled");
            return;
        }

        _logger.Information("Validating startup connections (timeout: {Timeout}s)...", timeoutSeconds);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            if (_options.UsesGateway)
                await ValidateGatewayAsync(timeoutCts.Token);
            else if (_options.UsesKafka)
                await ValidateKafkaAsync(timeoutCts.Token);
            else
                await ValidateRabbitMQAsync(timeoutCts.Token);

            await ValidateRedisAsync(timeoutCts.Token);
        }
        catch (InvalidOperationException ex) when (!cancellationToken.IsCancellationRequested)
        {
            Environment.ExitCode = 1;

            _logger.Fatal(ex, "Startup connection validation failed. The worker process will exit (forced after {Grace}s if it does not exit on its own).", ForcedExitGracePeriod.TotalSeconds);

            ArmForcedExit(ForcedExitGracePeriod);

            throw;
        }

        _logger.Information("All startup connections validated successfully");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private async Task ValidateRabbitMQAsync(CancellationToken cancellationToken)
    {
        var rabbitMQ = _options.RabbitMQ;
        var baseDelay = 2.0;
        var maxDelay = 10.0;
        var jitterRandom = new Random();

        var factory = new ConnectionFactory
        {
            HostName = rabbitMQ.Host,
            Port = rabbitMQ.Port,
            UserName = rabbitMQ.Username,
            Password = rabbitMQ.Password,
            VirtualHost = rabbitMQ.VirtualHost,
            RequestedConnectionTimeout = TimeSpan.FromSeconds(5)
        };

        var attempt = 0;

        while (true)
        {
            try
            {
                var connection = await factory.CreateConnectionAsync(cancellationToken);

                await connection.CloseAsync(cancellationToken);

                connection.Dispose();

                _logger.Information("RabbitMQ connection validated: {Host}:{Port}", rabbitMQ.Host, rabbitMQ.Port);

                return;
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException($"Failed to connect to RabbitMQ at {rabbitMQ.Host}:{rabbitMQ.Port} within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
            }
            catch (Exception ex)
            {
                attempt++;

                // Exponential backoff with jitter for startup retries
                var delay = Math.Min(baseDelay * Math.Pow(2, attempt - 1), maxDelay);

                var jitter = delay * 0.2 * (2 * jitterRandom.NextDouble() - 1);

                delay = Math.Max(1, delay + jitter);

                _logger.Warning("RabbitMQ not ready ({Host}:{Port}): {Error}. Retry #{Attempt} in {Delay:F1}s...", rabbitMQ.Host, rabbitMQ.Port, ex.Message, attempt, delay);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException($"Failed to connect to RabbitMQ at {rabbitMQ.Host}:{rabbitMQ.Port} within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
                }
            }
        }
    }

    private async Task ValidateGatewayAsync(CancellationToken cancellationToken)
    {
        // Throws for missing settings before anything is tried.
        using var client = Http.WorkerGatewayFactory.Create(_options, _logger);

        for (var attempt = 1; ; attempt++)
        {
            string error;

            try
            {
                await client.PingAsync(cancellationToken);

                _logger.Information("Worker gateway connection validated: {BaseUrl}", client.Address);

                return;
            }
            catch (Http.WorkerGatewayException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden)
            {
                // Waiting does not make a key valid.
                throw new InvalidOperationException($"The worker gateway at {client.Address} refused the API key: {ex.Message}", ex);
            }
            catch (OperationCanceledException)
            {
                throw GatewayTimeout(attempt);
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }

            _logger.Warning("Worker gateway not ready ({BaseUrl}): {Error}. Retry #{Attempt}...", client.Address, error, attempt);

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(2 * attempt, 10)), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw GatewayTimeout(attempt);
            }
        }
    }

    private InvalidOperationException GatewayTimeout(int attempts)
        => new($"Failed to connect to the worker gateway at {(_options.UsesGrpc ? _options.Grpc.Endpoint : _options.Http.BaseUrl)} within {_options.StartupConnectionTimeoutSeconds}s after {attempts} attempt(s). Worker cannot start.");

    private async Task ValidateKafkaAsync(CancellationToken cancellationToken)
    {
        var servers = _options.Kafka?.BootstrapServers;
        var attempt = 0;

        using var admin = new Confluent.Kafka.AdminClientBuilder(Kafka.KafkaWorkerClients.BuildClientConfig(_options.Kafka ?? new())).Build();

        while (true)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                var metadata = await Task.Run(() => admin.GetMetadata(TimeSpan.FromSeconds(5)), cancellationToken);

                if (metadata.Brokers.Count == 0)
                    throw new InvalidOperationException("No Kafka broker answered.");

                _logger.Information("Kafka connection validated: {Servers} ({Brokers} broker(s))", servers, metadata.Brokers.Count);

                return;
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException($"Failed to connect to Kafka at {servers} within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
            }
            catch (Exception ex)
            {
                attempt++;

                var delay = Math.Min(2.0 * Math.Pow(2, attempt - 1), 10.0);

                _logger.Warning("Kafka not ready ({Servers}): {Error}. Retry #{Attempt} in {Delay:F1}s...", servers, ex.Message, attempt, delay);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException($"Failed to connect to Kafka at {servers} within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
                }
            }
        }
    }

    private async Task ValidateRedisAsync(CancellationToken cancellationToken)
    {
        if (_redis == null)
        {
            _logger.Debug("Redis not configured, skipping validation");
            return;
        }

        var baseDelay = 2.0;
        var maxDelay = 10.0;
        var jitterRandom = new Random();
        var attempt = 0;

        while (true)
        {
            try
            {
                if (_redis.IsConnected)
                {
                    _logger.Information("Redis connection validated");
                    return;
                }

                throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "Redis is not connected");
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException($"Failed to connect to Redis within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
            }
            catch (Exception ex)
            {
                attempt++;

                var delay = Math.Min(baseDelay * Math.Pow(2, attempt - 1), maxDelay);

                var jitter = delay * 0.2 * (2 * jitterRandom.NextDouble() - 1);

                delay = Math.Max(1, delay + jitter);

                _logger.Warning("Redis not ready: {Error}. Retry #{Attempt} in {Delay:F1}s...", ex.Message, attempt, delay);

                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw new InvalidOperationException($"Failed to connect to Redis within {_options.StartupConnectionTimeoutSeconds}s after {attempt} attempt(s). Worker cannot start.");
                }
            }
        }
    }
}
