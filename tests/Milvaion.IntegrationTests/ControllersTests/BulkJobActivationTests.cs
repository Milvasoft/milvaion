using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Features.ScheduledJobs.SetScheduledJobsActive;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Net;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// PUT /jobs/active: switching many jobs on or off at once, as the runbook's emergency steps and the adoption guide's
/// rollback do.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for the bulk job switch.")]
public class BulkJobActivationTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _url = $"{GlobalConstant.RoutePrefix}/v1.0/jobs/active";

    [Fact]
    public async Task DisableSelected_ShouldSwitchOffOnlyThoseJobs_AndTakeThemOffTheSchedule()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var a = await SeedJobAsync("a");
        var b = await SeedJobAsync("b");
        var c = await SeedJobAsync("c");
        var client = await _factory.CreateClient().LoginAsync();

        var result = await SendAsync(client, new { isActive = false, jobIds = new[] { a.Id, b.Id } });

        result.Matched.Should().Be(2);
        result.Changed.Should().Be(2);
        result.ChangedJobIds.Should().BeEquivalentTo([a.Id, b.Id]);

        (await IsActiveAsync(a.Id)).Should().BeFalse();
        (await IsActiveAsync(b.Id)).Should().BeFalse();
        (await IsActiveAsync(c.Id)).Should().BeTrue();

        var store = _serviceProvider.GetRequiredService<ISchedulerStore>();
        (await store.GetScheduledTimeAsync(a.Id)).Should().BeNull();
        (await store.GetScheduledTimeAsync(b.Id)).Should().BeNull();
        (await store.GetScheduledTimeAsync(c.Id)).Should().NotBeNull();

        // One activity log entry for the whole operation.
        var logs = await GetDbContext().ActivityLogs.AsNoTracking().Where(l => l.Activity == UserActivity.SetScheduledJobsActive).ToListAsync();
        logs.Should().ContainSingle();
    }

    [Fact]
    public async Task DisableByTag_ShouldMatchTheWholeTagOnly()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var billing = await SeedJobAsync("billing job", tags: "team-a,billing");
        var billingEu = await SeedJobAsync("billing-eu job", tags: "billing-eu");
        var ops = await SeedJobAsync("ops job", tags: "ops");
        var client = await _factory.CreateClient().LoginAsync();

        var result = await SendAsync(client, new { isActive = false, tag = "billing" });

        result.Changed.Should().Be(1);
        (await IsActiveAsync(billing.Id)).Should().BeFalse();
        (await IsActiveAsync(billingEu.Id)).Should().BeTrue();
        (await IsActiveAsync(ops.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task DisableByWorker_ShouldSwitchOffThatWorkersJobs()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var mine = await SeedJobAsync("mine", workerId: "billing-worker");
        var other = await SeedJobAsync("other", workerId: "http-worker-01");
        var client = await _factory.CreateClient().LoginAsync();

        var result = await SendAsync(client, new { isActive = false, workerId = "billing-worker" });

        result.Changed.Should().Be(1);
        (await IsActiveAsync(mine.Id)).Should().BeFalse();
        (await IsActiveAsync(other.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task DisableAllThenEnableAll_ShouldLeaveExternalJobsAlone_AndPutRecurringJobsBackAtTheirNextRun()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var recurring = await SeedJobAsync("recurring", cron: "0 0 * * * *", executeAt: DateTime.UtcNow.AddDays(-20));
        var oneTime = await SeedJobAsync("one-time", executeAt: DateTime.UtcNow.AddHours(3));
        var alreadyOff = await SeedJobAsync("already off", isActive: false);
        var external = await SeedJobAsync("quartz", isExternal: true);
        var client = await _factory.CreateClient().LoginAsync();

        var off = await SendAsync(client, new { isActive = false, all = true });

        off.Matched.Should().Be(4);
        off.Changed.Should().Be(2);
        off.SkippedExternal.Should().Be(1);
        (await IsActiveAsync(external.Id)).Should().BeTrue("external jobs belong to their own scheduler");
        (await IsActiveAsync(alreadyOff.Id)).Should().BeFalse();

        var before = DateTime.UtcNow;
        var on = await SendAsync(client, new { isActive = true, all = true });

        on.Changed.Should().Be(3);
        (await IsActiveAsync(recurring.Id)).Should().BeTrue();

        // Never the frozen ExecuteAt from twenty days ago: that would fire the job the moment it is switched on.
        var store = _serviceProvider.GetRequiredService<ISchedulerStore>();
        var next = await store.GetScheduledTimeAsync(recurring.Id);
        next.Should().NotBeNull();
        next.Value.Should().BeAfter(before);

        (await store.GetScheduledTimeAsync(oneTime.Id)).Should().BeCloseTo(oneTime.ExecuteAt, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Request_WithoutAFilter_OrWithAllAndAFilter_ShouldBeRejected()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var job = await SeedJobAsync("untouched");
        var client = await _factory.CreateClient().LoginAsync();

        var none = await client.PutAsJsonAsync(_url, new { isActive = false });
        var mixed = await client.PutAsJsonAsync(_url, new { isActive = false, all = true, tag = "x" });

        (await none.Content.ReadFromJsonAsync<Response<SetScheduledJobsActiveResult>>()).IsSuccess.Should().BeFalse();
        (await mixed.Content.ReadFromJsonAsync<Response<SetScheduledJobsActiveResult>>()).IsSuccess.Should().BeFalse();
        (await IsActiveAsync(job.Id)).Should().BeTrue();
    }

    private async Task<SetScheduledJobsActiveResult> SendAsync(HttpClient client, object body)
    {
        var response = await client.PutAsJsonAsync(_url, body);

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var result = await response.Content.ReadFromJsonAsync<Response<SetScheduledJobsActiveResult>>();

        result.IsSuccess.Should().BeTrue(string.Join("; ", result.Messages?.Select(m => m.Message) ?? []));

        return result.Data;
    }

    private async Task<bool> IsActiveAsync(Guid id) => await GetDbContext().ScheduledJobs.AsNoTracking().Where(j => j.Id == id).Select(j => j.IsActive).SingleAsync();

    private async Task<ScheduledJob> SeedJobAsync(string name,
                                                 string tags = null,
                                                 string workerId = "test-worker",
                                                 string cron = null,
                                                 DateTime? executeAt = null,
                                                 bool isActive = true,
                                                 bool isExternal = false)
    {
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            DisplayName = $"{name} {Guid.NewGuid():N}",
            JobNameInWorker = "TestJob",
            Tags = tags,
            WorkerId = workerId,
            CronExpression = cron,
            ExecuteAt = executeAt ?? DateTime.UtcNow.AddHours(1),
            IsActive = isActive,
            IsExternal = isExternal,
            ExternalJobId = isExternal ? $"DEFAULT.{name}" : null,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername
        };

        var dbContext = GetDbContext();
        await dbContext.ScheduledJobs.AddAsync(job);
        await dbContext.SaveChangesAsync();

        if (isActive)
        {
            var store = _serviceProvider.GetRequiredService<ISchedulerStore>();
            await store.AddToScheduledSetAsync(job.Id, job.ExecuteAt);
            await store.CacheJobDetailsAsync(job, TimeSpan.FromHours(1));
        }

        return job;
    }
}
