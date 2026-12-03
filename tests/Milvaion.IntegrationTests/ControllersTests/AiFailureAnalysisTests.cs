using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Utils.Constants;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Net.Http.Json;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for AiFailureAnalysisController.")]
public class AiFailureAnalysisTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0";

    [Fact]
    public async Task Preview_ShouldNameTheJob_WhenTheExecutionHasNoNameOfItsOwn()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();
        var job = await SeedJobAsync();

        // A workflow step, and every execution from before names were copied.
        var occurrence = new JobOccurrence
        {
            Id = Guid.CreateVersion7(),
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            CorrelationId = Guid.CreateVersion7(),
            Status = JobOccurrenceStatus.Failed,
            CreatedAt = DateTime.UtcNow
        };

        await using var db = GetDbContext();
        db.JobOccurrences.Add(occurrence);
        await db.SaveChangesAsync();

        (await PromptAsync(client, occurrence.Id)).Should().Contain("Job: Nightly billing (BillingJob)").And.NotContain("Job:  (");

    }

    [Fact]
    public async Task Trigger_ShouldCopyTheNameOfTheJob()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();
        var job = await SeedJobAsync();

        await client.PostAsJsonAsync($"{_baseUrl}/jobs/job/trigger", new { jobId = job.Id, reason = "test" });

        var occurrence = await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.JobId == job.Id);

        occurrence.JobDisplayName.Should().Be("Nightly billing", "the execution list shows it, as it does for scheduled executions");
    }

    private static async Task<string> PromptAsync(HttpClient client, Guid occurrenceId)
    {
        using var body = JsonDocument.Parse(await client.GetStringAsync($"{_baseUrl}/aifailureanalysis/preview?OccurrenceId={occurrenceId}"));

        return body.RootElement.GetProperty("data").GetProperty("prompt").GetString();
    }

    private async Task<ScheduledJob> SeedJobAsync()
    {
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            DisplayName = "Nightly billing",
            JobNameInWorker = "BillingJob",
            WorkerId = "worker",
            ExecuteAt = DateTime.UtcNow.AddHours(1),
            IsActive = true
        };

        var db = _serviceProvider.GetRequiredService<MilvaionDbContext>();
        db.ScheduledJobs.Add(job);
        await db.SaveChangesAsync();

        return job;
    }
}
