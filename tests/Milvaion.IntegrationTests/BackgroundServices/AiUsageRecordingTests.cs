using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// AI worker results become usage rows.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class AiUsageRecordingTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private static string Result(string connection, int durationMs = 10)
        => $$"""{"Text":"hi","Provider":"Anthropic","ConfigName":"c","Connection":{{(connection == null ? "null" : $"\"{connection}\"")}},"Model":"m","InputTokens":1000000,"OutputTokens":1000000,"DurationMs":{{durationMs}}}""";

    private Task RecordAsync(Guid occurrenceId, string result)
        => _serviceProvider.GetRequiredService<IAiUsageRecorder>().RecordWorkerResultsAsync(new Dictionary<Guid, string> { [occurrenceId] = result });

    private async Task<JobOccurrence> SeedAiOccurrenceAsync(string jobName = AiJobConnection.JobName)
    {
        var job = await SeedScheduledJobAsync(jobName, workerId: $"w{Guid.NewGuid():N}");

        return await SeedJobOccurrenceAsync(job.Id, job.JobNameInWorker, JobOccurrenceStatus.Running);
    }

    [Fact]
    public async Task Result_ShouldBeRecordedOnceWithThePricesOfTheConnection()
    {
        await InitializeAsync();

        var name = $"u{Guid.NewGuid():N}";
        var db = GetDbContext();

        db.AiConnections.Add(new AiConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = name, Provider = AiConnectionProvider.Anthropic, DefaultModel = "m", InputPricePerMillion = 4m, OutputPricePerMillion = 20m });
        await db.SaveChangesAsync();

        var occurrence = await SeedAiOccurrenceAsync();

        await RecordAsync(occurrence.Id, Result(name));
        await RecordAsync(occurrence.Id, Result(name));

        var usage = await GetDbContext().AiUsages.SingleAsync(u => u.OccurrenceId == occurrence.Id);
        usage.Cost.Should().Be(24m);
        usage.InputPricePerMillion.Should().Be(4m);
        usage.ConnectionName.Should().Be(name);
        usage.Source.Should().Be(AiUsageSource.Worker);

        // A later price does not change what was recorded.
        await GetDbContext().AiConnections.Where(c => c.Name == name).ExecuteUpdateAsync(s => s.SetProperty(c => c.InputPricePerMillion, 100m));
        (await GetDbContext().AiUsages.SingleAsync(u => u.OccurrenceId == occurrence.Id)).Cost.Should().Be(24m);

        await RecordAsync(occurrence.Id, Result(name, durationMs: 11));
        (await GetDbContext().AiUsages.CountAsync(u => u.OccurrenceId == occurrence.Id)).Should().Be(2, "a rerun is another call");
    }

    [Fact]
    public async Task Result_OfTheWorkersOwnConfiguration_ShouldHaveAnUnknownCost()
    {
        await InitializeAsync();

        var occurrence = await SeedAiOccurrenceAsync();

        await RecordAsync(occurrence.Id, Result(null));

        var usage = await GetDbContext().AiUsages.SingleAsync(u => u.OccurrenceId == occurrence.Id);
        usage.Cost.Should().BeNull();
        usage.ConnectionId.Should().BeNull();
        usage.ConnectionName.Should().Be("c");
    }

    [Fact]
    public async Task Result_OfAnotherKindOfJob_ShouldNotBeRecorded()
    {
        await InitializeAsync();

        var occurrence = await SeedAiOccurrenceAsync("HttpRequestSenderJob");

        await RecordAsync(occurrence.Id, Result(null));

        (await GetDbContext().AiUsages.AnyAsync(u => u.OccurrenceId == occurrence.Id)).Should().BeFalse();
    }
}
