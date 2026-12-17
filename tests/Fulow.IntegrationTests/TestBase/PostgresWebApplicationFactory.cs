using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Fulow.IntegrationTests.TestBase;

/// <summary>
/// API host that keeps everything in PostgreSQL: transport and coordination. No Redis or RabbitMQ container is started and
/// their settings point nowhere, so a service that still needs one of them fails here.
/// </summary>
public class PostgresWebApplicationFactory : CustomWebApplicationFactory
{
    protected override string DatabaseName => "testDb_postgres";

    protected override bool UsesBrokers => false;

    private static Dictionary<string, string> Settings => new()
    {
        ["FulowConfig:Transport:Type"] = "Postgres",
        ["FulowConfig:Coordination:Type"] = "Postgres",
        ["FulowConfig:PostgresTransport:PollIntervalMs"] = "200",
        ["FulowConfig:PostgresTransport:LeaseSeconds"] = "3",
        ["FulowConfig:Redis:ConnectionString"] = "127.0.0.1:1",
        ["FulowConfig:RabbitMQ:Host"] = "127.0.0.1",
        ["FulowConfig:RabbitMQ:Port"] = "1",
        ["FulowConfig:StatusTracker:Enabled"] = "true",
        ["FulowConfig:StatusTracker:BatchIntervalMs"] = "200",
        ["FulowConfig:LogCollector:Enabled"] = "true",
        ["FulowConfig:FailedOccurrenceHandler:Enabled"] = "true",
        ["FulowConfig:WorkerAutoDiscovery:Enabled"] = "true",
        ["WorkerGateway:Grpc:Enabled"] = "true",
    };

    protected override void ConfigureAdditionalEnvironmentVariables()
    {
        foreach (var (key, value) in Settings)
            Environment.SetEnvironmentVariable(key.Replace(":", "__"), value);
    }

    protected override void ClearAdditionalEnvironmentVariables()
    {
        foreach (var key in Settings.Keys)
            Environment.SetEnvironmentVariable(key.Replace(":", "__"), null);

        // The base sets these on every build; put back the values the other collections expect.
        foreach (var service in new[] { "StatusTracker", "LogCollector", "FailedOccurrenceHandler", "WorkerAutoDiscovery" })
            Environment.SetEnvironmentVariable($"FulowConfig__{service}__Enabled", "false");
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // Added after the base's in-memory values, so these win for options read late.
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(Settings));
    }
}

[CollectionDefinition(nameof(PostgresTestCollection))]
public class PostgresTestCollection : ICollectionFixture<PostgresWebApplicationFactory>;
