using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Fulow.Application.Dtos.ScheduledJobDtos;
using Fulow.Application.Features.ScheduledJobs.GetUpcomingExecutionList;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Utils.Constants;
using Fulow.Application.Utils.Extensions;
using Fulow.Application.Utils.Models.Options;
using Fulow.Infrastructure.BackgroundServices;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.IntegrationTests.TestBase;
using Milvasoft.Fulow.Sdk.Domain;
using Milvasoft.Components.Rest.Request;
using Milvasoft.DataAccess.EfCore.Bulk;
using Xunit.Abstractions;

namespace Fulow.IntegrationTests.Services;

/// <summary>
/// Queries that take a number of rows say which ones: without an order the database may answer with any of them, and EF
/// logs "Skip/Take without OrderBy" each time. Here that warning is an error.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class RowLimitOrderTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private FulowDbContext StrictContext()
        => new(new DbContextOptionsBuilder<FulowDbContext>()
               .UseNpgsql(_factory.GetConnectionString())
               .ConfigureWarnings(w => w.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning))
               .Options);

    private sealed class Accessor(FulowDbContext context) : IFulowDbContextAccessor
    {
        public IMilvaBulkDbContextBase GetDbContext() => context;
    }

    [Fact]
    public async Task PagedList_WithoutASort_ShouldStillHaveAnOrder()
    {
        await InitializeAsync();
        await using var context = StrictContext();

        var page = async () => await context.Set<ScheduledJob>().ToListResponseAsync(new ListRequest { PageNumber = 1, RowCount = 5 }, j => j.Id);

        await page.Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("job")]
    public async Task UpcomingExecutions_ShouldReadJobsAndWorkflowsInAnOrder(string searchTerm)
    {
        await InitializeAsync();
        await using var context = StrictContext();

        var handler = new GetUpcomingExecutionListQueryHandler(new Accessor(context),
                                                               _serviceProvider.GetRequiredService<ISchedulerStore>(),
                                                               _serviceProvider.GetRequiredService<IAdminService>(),
                                                               _serviceProvider.GetRequiredService<IOptions<WorkflowEngineOptions>>());

        var list = async () => await handler.Handle(new GetUpcomingExecutionListQuery { SearchTerm = searchTerm, Limit = 10 }, CancellationToken.None);

        await list.Should().NotThrowAsync();
    }

    [Fact]
    public async Task DispatchRetries_ShouldBeReadInAnOrder()
    {
        await InitializeAsync();
        await using var context = StrictContext();

        var read = async () => await JobDispatcherService.ReadDispatchRetriesAsync(context, DateTime.UtcNow, 3).ToListAsync();

        await read.Should().NotThrowAsync();
    }
}
