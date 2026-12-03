using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvaion.Application.Features.ScheduledJobs.GetUpcomingExecutionList;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Extensions;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Components.Rest.Request;
using Milvasoft.DataAccess.EfCore.Bulk;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// Queries that take a number of rows say which ones: without an order the database may answer with any of them, and EF
/// logs "Skip/Take without OrderBy" each time. Here that warning is an error.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class RowLimitOrderTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private MilvaionDbContext StrictContext()
        => new(new DbContextOptionsBuilder<MilvaionDbContext>()
               .UseNpgsql(_factory.GetConnectionString())
               .ConfigureWarnings(w => w.Throw(CoreEventId.RowLimitingOperationWithoutOrderByWarning))
               .Options);

    private sealed class Accessor(MilvaionDbContext context) : IMilvaionDbContextAccessor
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
