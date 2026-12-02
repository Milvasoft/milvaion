using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Milvaion.Infrastructure.BackgroundServices;

namespace Milvaion.IntegrationTests.TestBase;

/// <summary>
/// Factory for Services &amp; BackgroundServices test collection.
/// Uses an isolated database "testDb_services" to enable parallel execution
/// with the Controllers test collection.
/// </summary>
public class ServicesWebApplicationFactory : CustomWebApplicationFactory
{
    protected override string DatabaseName => "testDb_services";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        // The tests start their own dispatchers. A host that runs one too polls the same schedule every second and may take a
        // job first, with the real publisher instead of the test's. The option that disables it would also pause theirs.
        builder.ConfigureTestServices(services =>
        {
            foreach (var dispatcher in services.Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(JobDispatcherService)).ToList())
                services.Remove(dispatcher);
        });
    }
}
