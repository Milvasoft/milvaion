using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;

namespace Milvaion.IntegrationTests.TestBase;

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
        ["MilvaionConfig:Transport:Type"] = "Postgres",
        ["MilvaionConfig:Coordination:Type"] = "Postgres",
        ["MilvaionConfig:PostgresTransport:PollIntervalMs"] = "200",
        ["MilvaionConfig:PostgresTransport:LeaseSeconds"] = "3",
        ["MilvaionConfig:Redis:ConnectionString"] = "127.0.0.1:1",
        ["MilvaionConfig:RabbitMQ:Host"] = "127.0.0.1",
        ["MilvaionConfig:RabbitMQ:Port"] = "1",
        ["MilvaionConfig:StatusTracker:Enabled"] = "true",
        ["MilvaionConfig:StatusTracker:BatchIntervalMs"] = "200",
        ["MilvaionConfig:LogCollector:Enabled"] = "true",
        ["MilvaionConfig:FailedOccurrenceHandler:Enabled"] = "true",
        ["MilvaionConfig:WorkerAutoDiscovery:Enabled"] = "true",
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
            Environment.SetEnvironmentVariable($"MilvaionConfig__{service}__Enabled", "false");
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
