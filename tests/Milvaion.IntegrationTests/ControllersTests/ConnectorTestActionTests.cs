using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Models;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The test of a connector action runs as a job occurrence of the HTTP worker, which a queue stands in for here.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Testing connector actions.")]
public class ConnectorTestActionTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _url = $"{GlobalConstant.RoutePrefix}/v1.0/connectors";

    [Fact]
    public async Task Test_ShouldDispatchTheActionToTheHttpWorker()
    {
        var (admin, connectionId, token) = await ArrangeAsync();

        // No worker yet: nothing is created.
        (await TestAsync(admin, connectionId, "sendMessage", """{"channel":"#ops","text":"hi"}""")).Should().Contain("No active HTTP worker");
        (await GetDbContext().ScheduledJobs.AnyAsync()).Should().BeFalse();

        var workerId = $"http-{Guid.NewGuid():N}"[..20];

        await _factory.Services.GetRequiredService<IWorkerStore>().RegisterWorkerAsync(new WorkerDiscoveryRequest
        {
            WorkerId = workerId,
            InstanceId = $"{workerId}-1",
            DisplayName = "HTTP worker",
            JobTypes = ["HttpRequestSenderJob"],
            RoutingPatterns = new() { ["HttpRequestSenderJob"] = $"{workerId}.*" },
            MaxParallelJobs = 4
        });

        // Refused before anything is queued.
        (await TestAsync(admin, connectionId, "sendMessage", """{"channel":"#ops","text":"{{secret:other}}"}""")).Should().Contain("secret reference");
        (await TestAsync(admin, connectionId, "sendMessage", """{"channel":"#ops"}""")).Should().Contain("text is required");
        (await TestAsync(admin, connectionId, "nothing", "{}")).Should().Contain("no such action");
        (await GetDbContext().JobOccurrences.AnyAsync()).Should().BeFalse();

        await using var rabbit = await RabbitQueue.BindAsync(_factory, new ScheduledJob { RoutingPattern = $"{workerId}.*" });

        var answer = await TestAsync(admin, connectionId, "sendMessage", """{"channel":"#ops","text":"hi"}""");
        var occurrenceId = JsonNode.Parse(answer)!["data"]!.GetValue<Guid>();

        var message = JsonDocument.Parse(await rabbit.GetAsync()).RootElement;
        var data = JsonNode.Parse(message.GetProperty("jobData").GetString())!;

        data["url"]!.GetValue<string>().Should().Be("https://slack.com/api/chat.postMessage");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be(token);

        var job = await GetDbContext().ScheduledJobs.AsNoTracking().SingleAsync();
        job.Tags.Should().Be("connector-test");
        job.JobData.Should().Be("{}", "the input of a test is not stored on the job");
        job.CronExpression.Should().BeNull();
        (await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync()).Id.Should().Be(occurrenceId);

        // The second test reuses the job.
        await TestAsync(admin, connectionId, "updateMessage", """{"channel":"C1","ts":"1","text":"new"}""");
        (await GetDbContext().ScheduledJobs.CountAsync()).Should().Be(1);
        (await GetDbContext().JobOccurrences.CountAsync()).Should().Be(2);
    }

    private async Task<(HttpClient Admin, Guid ConnectionId, string Token)> ArrangeAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        var db = GetDbContext();
        var token = $"token-{Guid.NewGuid():N}";
        var (encrypted, keyId) = _factory.Services.GetRequiredService<ISecretCipher>().Encrypt(token, ISecretCipher.ContextFor(ProjectDefaults.DefaultProjectId, "slack-token"));
        var connection = new ConnectorConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = "ops", ConnectorKey = "slack", Auth = "token", Secrets = new() { ["token"] = "slack-token" } };

        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = "slack-token", EncryptedValue = encrypted, KeyId = keyId });
        db.ConnectorConnections.Add(connection);
        await db.SaveChangesAsync();

        return (await _factory.CreateClient().LoginAsync(), connection.Id, token);
    }

    private static async Task<string> TestAsync(HttpClient client, Guid connectionId, string action, string input)
        => await (await client.PostAsJsonAsync($"{_url}/connection/test", new { ConnectionId = connectionId, Action = action, Input = JsonNode.Parse(input) })).Content.ReadAsStringAsync();
}
