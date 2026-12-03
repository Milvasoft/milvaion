using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Npgsql;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// How the API and the workers talk.
/// </summary>
public enum Topology
{
    /// <summary>Redis coordination, RabbitMQ transport, workers on RabbitMQ.</summary>
    RabbitRedis,

    /// <summary>PostgreSQL for everything, workers over the worker gateway (HTTP).</summary>
    PostgresOnly,
}

/// <summary>
/// One complete Milvaion installation: containers for the infrastructure, the API as one or more processes, and chaos
/// workers as processes. Every container has a fixed host port, so it can be stopped and started again and the API and
/// the workers find it where it was.
/// </summary>
public abstract class ChaosStack : IAsyncLifetime
{
    private const string _postgresPassword = "postgres";
    private static readonly string _jwtKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static readonly string _apiKeySecret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static readonly string _encryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
    private static readonly string _fileKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(8));

    private readonly Dictionary<int, ApiInstance> _apis = [];
    private readonly List<ManagedProcess> _workers = [];
    private readonly Lock _workersLock = new();

    public abstract Topology Topology { get; }

    public PostgreSqlContainer Postgres { get; private set; }

    public RedisContainer Redis { get; private set; }

    public RabbitMqContainer RabbitMq { get; private set; }

    public int PostgresPort { get; } = FreePort();

    public int RedisPort { get; } = FreePort();

    public int RabbitMqPort { get; } = FreePort();

    /// <summary>
    /// Logs, ledger and worker storage of this run.
    /// </summary>
    public string RunDirectory { get; }

    /// <summary>
    /// Where the chaos jobs record their starts and finishes.
    /// </summary>
    public string LedgerDirectory => Path.Combine(RunDirectory, "ledger");

    public string LogDirectory => Path.Combine(RunDirectory, "logs");

    public string AdminPassword { get; } = $"Chaos-{Guid.NewGuid():N}!Aa1";

    /// <summary>
    /// Client of API instance 0, signed in as the root user.
    /// </summary>
    public MilvaionClient Client { get; private set; }

    public ChaosDatabase Database { get; private set; }

    public LedgerReader Ledger { get; private set; }

    /// <summary>
    /// Key the gateway workers connect with (PostgreSQL-only topology).
    /// </summary>
    public string GatewayApiKey { get; private set; }

    protected ChaosStack()
    {
        RunDirectory = Path.Combine(AppContext.BaseDirectory, "chaos-runs", $"{GetType().Name}-{DateTime.UtcNow:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(RunDirectory);
    }

    public string PostgresConnectionString => $"Host=127.0.0.1;Port={PostgresPort};Database=MilvaionDb;Username=postgres;Password={_postgresPassword}";

    public async Task InitializeAsync()
    {
        var starts = new List<Task>
        {
            StartWithRetryAsync(() => new PostgreSqlBuilder("postgres:16-alpine")
                .WithDatabase("MilvaionDb")
                .WithUsername("postgres")
                .WithPassword(_postgresPassword)
                .WithPortBinding(PostgresPort, 5432)
                .WithCleanUp(true)
                .Build(), c => Postgres = c)
        };

        if (Topology == Topology.RabbitRedis)
        {
            // Append-only file, as in deploy/compose/all-in-one.yml: a restart keeps the schedule.
            starts.Add(StartWithRetryAsync(() => new RedisBuilder("redis:7-alpine")
                .WithCommand("--appendonly", "yes")
                .WithPortBinding(RedisPort, 6379)
                .WithCleanUp(true)
                .Build(), c => Redis = c));

            starts.Add(StartWithRetryAsync(() => new RabbitMqBuilder("rabbitmq:3-management-alpine")
                .WithUsername("guest")
                .WithPassword("guest")
                .WithHostname("chaos-rabbit")
                .WithPortBinding(RabbitMqPort, 5672)
                .WithCleanUp(true)
                .Build(), c => RabbitMq = c));
        }

        await Task.WhenAll(starts);
        Database = new ChaosDatabase(PostgresConnectionString);
        Ledger = new LedgerReader(LedgerDirectory);

        var first = await StartApiAsync(0);

        var token = first.SetupToken ?? throw new InvalidOperationException("The API printed no setup token.");

        Client = new MilvaionClient(first.BaseUrl);

        await Client.CompleteSetupAsync(token, AdminPassword);
        await Client.LoginAsync(AdminPassword);

        if (Topology == Topology.PostgresOnly)
            GatewayApiKey = await Client.CreateApiKeyAsync("chaos-gateway", await Database.PermissionIdAsync("WorkerGateway", "Connect"));
    }

    /// <summary>
    /// Starts a container with a deadline. A readiness check that never returns (seen on a loaded Docker Desktop) gets a
    /// fresh container instead of blocking the run.
    /// </summary>
    private static async Task StartWithRetryAsync<T>(Func<T> build, Action<T> assign) where T : IContainer
    {
        for (var attempt = 1; ; attempt++)
        {
            var container = build();

            using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));

            try
            {
                await container.StartAsync(deadline.Token);
                assign(container);
                return;
            }
            catch (Exception) when (attempt < 3)
            {
                await container.DisposeAsync();
            }
        }
    }

    #region API

    public ApiInstance Api(int index) => _apis.GetValueOrDefault(index);

    /// <summary>
    /// Starts API instance <paramref name="index"/> (again) on its own port and waits until it answers.
    /// </summary>
    public async Task<ApiInstance> StartApiAsync(int index, IReadOnlyDictionary<string, string> extraSettings = null)
    {
        if (!_apis.TryGetValue(index, out var api))
        {
            api = new ApiInstance(index, FreePort());
            _apis[index] = api;
        }

        if (api.Process is { HasExited: false })
            return api;

        api.Process?.Dispose();

        var environment = ApiEnvironment(api.Port);

        if (extraSettings != null)
        {
            foreach (var (key, value) in extraSettings)
                environment[key] = value;
        }

        api.Process = ManagedProcess.Start($"api{index}", ApiDllPath, environment, LogDirectory);

        // Migrations run on the first start; a loaded CI machine can take a while.
        await Wait.UntilAsync(async () => await IsLiveAsync(api.BaseUrl), TimeSpan.FromSeconds(240), () => $"API {index} to answer. Last output:{Environment.NewLine}{api.Process.Tail(30)}", failFast: () => api.Process.HasExited ? $"API {index} exited:{Environment.NewLine}{api.Process.Tail(60)}" : null);

        var tokenLine = api.Process.Lines.FirstOrDefault(l => l.StartsWith("Milvaion setup token: ", StringComparison.Ordinal));

        api.SetupToken = tokenLine?["Milvaion setup token: ".Length..].Trim();

        return api;
    }

    /// <summary>
    /// Kills API instance <paramref name="index"/> without a shutdown.
    /// </summary>
    public void KillApi(int index) => _apis.GetValueOrDefault(index)?.Process?.Kill();

    private static async Task<bool> IsLiveAsync(string baseUrl)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        try
        {
            var response = await http.GetAsync($"{baseUrl}/api/v1/healthcheck/live");

            return response.IsSuccessStatusCode;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private Dictionary<string, string> ApiEnvironment(int port)
    {
        var environment = new Dictionary<string, string>
        {
            ["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}",
            ["ASPNETCORE_ENVIRONMENT"] = "Production",
            ["MILVA_ENV"] = "chaos",
            ["ConnectionStrings__DefaultConnectionString"] = $"{PostgresConnectionString};Pooling=true;Maximum Pool Size=40;Command Timeout=30;Timeout=5",
            ["Milvasoft__Identity__Token__SymmetricPublicKey"] = _jwtKey,
            ["MilvaionConfig__ApiKey__Secret"] = _apiKeySecret,
            ["MilvaionConfig__Secrets__Database__EncryptionKey"] = _encryptionKey,
            ["Milvasoft__FileOperations__Json__EncryptionKey"] = _fileKey,
            ["MilvaionConfig__Logging__Seq__Enabled"] = "false",
            ["MilvaionConfig__OpenTelemetry__Enabled"] = "false",
            ["MilvaionConfig__RateLimiting__LoginPermitPerMinute"] = "0",
            ["MilvaionConfig__JobAutoDisable__Enabled"] = "false",

            // Faster failure detection than production defaults, so a test does not wait minutes.
            ["MilvaionConfig__ZombieOccurrenceDetector__CheckIntervalSeconds"] = "5",
            ["MilvaionConfig__WorkflowEngine__PollingIntervalSeconds"] = "1",
            ["MilvaionConfig__WorkflowEngine__SweepIntervalSeconds"] = "5",
            ["MilvaionConfig__WorkflowEngine__ClaimSeconds"] = "15",
            ["MilvaionConfig__RabbitMQ__NetworkRecoveryInterval"] = "2",
        };

        if (Topology == Topology.RabbitRedis)
        {
            environment["MilvaionConfig__Redis__ConnectionString"] = $"127.0.0.1:{RedisPort}";
            environment["MilvaionConfig__RabbitMQ__Host"] = "127.0.0.1";
            environment["MilvaionConfig__RabbitMQ__Port"] = RabbitMqPort.ToString();
            environment["MilvaionConfig__RabbitMQ__Username"] = "guest";
            environment["MilvaionConfig__RabbitMQ__Password"] = "guest";
        }
        else
        {
            environment["MilvaionConfig__Coordination__Type"] = "Postgres";
            environment["MilvaionConfig__Transport__Type"] = "Postgres";
            environment["MilvaionConfig__PostgresTransport__LeaseSeconds"] = "10";
            environment["MilvaionConfig__PostgresTransport__PollIntervalMs"] = "200";
        }

        return environment;
    }

    #endregion

    #region Workers

    /// <summary>
    /// Starts a chaos worker process and waits until the API knows it and it consumes.
    /// </summary>
    public async Task<ManagedProcess> StartWorkerAsync(string workerId, IReadOnlyDictionary<string, string> extraSettings = null, int apiIndex = 0)
    {
        var environment = new Dictionary<string, string>
        {
            ["DOTNET_ENVIRONMENT"] = "Production",
            ["Worker__WorkerId"] = workerId,
            ["CHAOS_LEDGER_DIR"] = LedgerDirectory,
            ["Worker__OfflineResilience__LocalStoragePath"] = Path.Combine(RunDirectory, "worker-data", Guid.NewGuid().ToString("N")),
        };

        if (Topology == Topology.RabbitRedis)
        {
            environment["Worker__RabbitMQ__Host"] = "127.0.0.1";
            environment["Worker__RabbitMQ__Port"] = RabbitMqPort.ToString();
            environment["Worker__RabbitMQ__Username"] = "guest";
            environment["Worker__RabbitMQ__Password"] = "guest";
            environment["Worker__Redis__ConnectionString"] = $"127.0.0.1:{RedisPort}";
        }
        else
        {
            environment["Worker__Transport__Type"] = "Http";
            environment["Worker__Http__BaseUrl"] = Api(apiIndex).BaseUrl;
            environment["Worker__Http__ApiKey"] = GatewayApiKey;
            environment["Worker__Http__LeaseWaitSeconds"] = "5";
        }

        if (extraSettings != null)
        {
            foreach (var (key, value) in extraSettings)
                environment[key] = value;
        }

        var process = ManagedProcess.Start($"worker-{workerId}", WorkerDllPath, environment, LogDirectory);

        lock (_workersLock)
            _workers.Add(process);

        await process.WaitForLineAsync(l => l.StartsWith("CHAOS-WORKER-PID", StringComparison.Ordinal), TimeSpan.FromSeconds(60), "its start line");

        if (Topology == Topology.RabbitRedis)
        {
            // One consumer per job type.
            await Wait.UntilAsync(() => Task.FromResult(process.Lines.Count(l => l.Contains("is now consuming from queue", StringComparison.Ordinal)) >= 3),
                                  TimeSpan.FromSeconds(90), () => $"worker {workerId} to consume. Last output:{Environment.NewLine}{process.Tail(30)}",
                                  failFast: () => process.HasExited ? $"worker {workerId} exited:{Environment.NewLine}{process.Tail(40)}" : null);
        }

        await Wait.UntilAsync(async () => await Client.IsWorkerActiveAsync(workerId), TimeSpan.FromSeconds(90), () => $"worker {workerId} to register with the API. Last output:{Environment.NewLine}{process.Tail(30)}",
                              failFast: () => process.HasExited ? $"worker {workerId} exited:{Environment.NewLine}{process.Tail(40)}" : null);

        return process;
    }

    /// <summary>
    /// When each killed process died, so the ledger can tell where an unfinished attempt ended.
    /// </summary>
    public Dictionary<int, DateTime> ProcessEnds { get; } = [];

    /// <summary>
    /// Kills a worker without a shutdown: no acks, no final status, nothing flushed.
    /// </summary>
    public void KillWorker(ManagedProcess worker)
    {
        var id = worker.Id;

        worker.Kill();

        lock (_workersLock)
            ProcessEnds[id] = DateTime.UtcNow;
    }

    /// <summary>
    /// Kills every worker process started so far.
    /// </summary>
    public void KillAllWorkers()
    {
        lock (_workersLock)
        {
            foreach (var worker in _workers)
            {
                if (!worker.HasExited)
                    ProcessEnds[worker.Id] = DateTime.UtcNow;

                worker.Dispose();
            }

            _workers.Clear();
        }
    }

    #endregion

    #region Infrastructure faults

    /// <summary>
    /// Stops a container, keeps it down for <paramref name="downtime"/> and starts it again on the same port.
    /// </summary>
    public static async Task RestartAsync(IContainer container, TimeSpan downtime)
    {
        await container.StopAsync();
        await Task.Delay(downtime);

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));

        await container.StartAsync(deadline.Token);
    }

    /// <summary>
    /// Freezes a container (its connections hang rather than fail) for <paramref name="duration"/>.
    /// </summary>
    public static async Task PauseAsync(IContainer container, TimeSpan duration)
    {
        await container.PauseAsync();
        await Task.Delay(duration);
        await container.UnpauseAsync();
    }

    #endregion

    #region Paths

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);

            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Milvaion.slnx")))
                directory = directory.Parent;

            return directory?.FullName ?? throw new InvalidOperationException("Could not find the repository root (Milvaion.slnx) above " + AppContext.BaseDirectory);
        }
    }

    // bin/<Configuration>/net11.0 of this assembly.
    private static string Configuration => new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Parent!.Name;

    private static string ApiDllPath => Existing(Path.Combine(RepositoryRoot, "src", "Milvaion.Api", "bin", Configuration, "net11.0", "Milvaion.Api.dll"));

    private static string WorkerDllPath => Existing(Path.Combine(RepositoryRoot, "tests", "Milvaion.ChaosTests.Worker", "bin", Configuration, "net11.0", "Milvaion.ChaosTests.Worker.dll"));

    private static string Existing(string path) => File.Exists(path) ? path : throw new FileNotFoundException($"Build the solution first: {path} does not exist.", path);

    #endregion

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);

        listener.Start();

        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public async Task DisposeAsync()
    {
        KillAllWorkers();

        foreach (var api in _apis.Values)
            api.Process?.Dispose();

        Client?.Dispose();

        if (Database != null)
            await Database.DisposeAsync();

        var stops = new List<Task>();

        foreach (var container in new IContainer[] { Postgres, Redis, RabbitMq }.Where(c => c != null))
            stops.Add(container.DisposeAsync().AsTask());

        await Task.WhenAny(Task.WhenAll(stops), Task.Delay(TimeSpan.FromSeconds(30)));

        NpgsqlConnection.ClearAllPools();
    }
}

/// <summary>
/// One API process slot. Keeps its port across restarts.
/// </summary>
public sealed class ApiInstance(int index, int port)
{
    public int Index { get; } = index;

    public int Port { get; } = port;

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public ManagedProcess Process { get; set; }

    public string SetupToken { get; set; }

    public bool IsRunning => Process is { HasExited: false };
}

public sealed class RabbitRedisStack : ChaosStack
{
    public override Topology Topology => Topology.RabbitRedis;
}

public sealed class PostgresOnlyStack : ChaosStack
{
    public override Topology Topology => Topology.PostgresOnly;
}

[CollectionDefinition(Name)]
public sealed class RabbitRedisCollection : ICollectionFixture<RabbitRedisStack>
{
    public const string Name = "Chaos: Redis + RabbitMQ";
}

[CollectionDefinition(Name)]
public sealed class PostgresOnlyCollection : ICollectionFixture<PostgresOnlyStack>
{
    public const string Name = "Chaos: PostgreSQL only";
}
