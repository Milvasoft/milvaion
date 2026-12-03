using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;

namespace Milvaion.UnitTests.WorkerSdkTests;

/// <summary>
/// AddHealthCheckEndpoints registers the checks of the worker's transport. The API worker template used to register
/// Redis and RabbitMQ itself as well, so every check was there twice.
/// </summary>
[Trait("SDK Unit Tests", "Health check endpoint registration.")]
public class HealthCheckEndpointsTests
{
    private static IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
    {
        ["Worker:WorkerId"] = "api-worker",
        ["Worker:HealthCheck:Enabled"] = "true",
        ["Worker:Redis:ConnectionString"] = "localhost:6379",
    }).Build();

    private static List<string> Names(IServiceCollection services)
        => [.. services.BuildServiceProvider().GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value.Registrations.Select(r => r.Name)];

    [Fact]
    public void AddHealthCheckEndpoints_ShouldRegisterTheTransportChecksOnce()
    {
        var services = new ServiceCollection();

        services.AddHealthCheckEndpoints(Config());

        Names(services).Should().OnlyHaveUniqueItems().And.Contain(["Redis", "RabbitMQ"]);
    }

    [Fact]
    public void ApiWorkerTemplate_ShouldNotAddTheTransportChecksAgain()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Milvaion.slnx")))
            directory = directory.Parent;

        var program = File.ReadAllText(Path.Combine(directory!.FullName, "src", "Workers", "Milvasoft.Templates.Milvaion", "content", "ApiWorker", "Program.cs"));

        program.Should().Contain("AddHealthCheckEndpoints");
        program.Should().NotContain("AddCheck<", because: "AddHealthCheckEndpoints adds the checks, and a name registered twice is refused");
    }
}
