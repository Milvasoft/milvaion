using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.RabbitMQ;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.ControllersTests;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// AI connections through the real publisher: the key is in the worker's message and nowhere else.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class AiConnectionDispatchTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task Publish_ShouldPutTheKeyInTheWorkersCopyOnly()
    {
        await InitializeAsync();

        var key = $"ai-key-{Guid.NewGuid():N}";
        var name = $"conn-{Guid.NewGuid():N}";

        await SeedConnectionAsync(name, key, ProjectDefaults.DefaultProjectId);

        var (job, occurrence) = await SeedAiJobAsync(AiJobConnection.JobName, name);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        (await _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.CorrelationId)).Should().BeTrue();

        var workerCopy = JsonDocument.Parse(await rabbit.GetAsync()).RootElement.GetProperty("jobData").GetString();
        var read = JsonSerializer.Deserialize<AiJobConnection>(workerCopy, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        read.ResolvedConnection.ApiKey.Should().Be(key);
        read.ResolvedConnection.DefaultModel.Should().Be("test-model");

        (await GetDbContext().ScheduledJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id)).JobData.Should().NotContain(key).And.NotContain(AiJobConnection.SettingsProperty);
        (await _serviceProvider.GetRequiredService<ISecretTemplateStore>().GetAsync(occurrence.CorrelationId)).Should().Be(job.JobData);
    }

    [Fact]
    public async Task Publish_OfAnotherKindOfJob_ShouldNotBeGivenTheConnection()
    {
        await InitializeAsync();

        var key = $"ai-key-{Guid.NewGuid():N}";
        var name = $"conn-{Guid.NewGuid():N}";

        await SeedConnectionAsync(name, key, ProjectDefaults.DefaultProjectId);

        var (job, occurrence) = await SeedAiJobAsync("HttpRequestSenderJob", name);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        await _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.CorrelationId);

        (await rabbit.GetAsync()).Should().NotContain(key).And.NotContain(AiJobConnection.SettingsProperty);
    }

    [Fact]
    public async Task Publish_ShouldNotFindAConnectionOfAnotherProject()
    {
        await InitializeAsync();

        var key = $"ai-key-{Guid.NewGuid():N}";
        var name = $"conn-{Guid.NewGuid():N}";
        var db = GetDbContext();
        var other = new Project { Slug = $"p{Guid.NewGuid():N}"[..20], Name = "Other", CreationDate = DateTime.UtcNow, CreatorUserName = "test" };

        db.Projects.Add(other);
        await db.SaveChangesAsync();

        await SeedConnectionAsync(name, key, other.Id);

        var (job, occurrence) = await SeedAiJobAsync(AiJobConnection.JobName, name);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        await _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.CorrelationId);

        (await rabbit.GetAsync()).Should().NotContain(key).And.NotContain(AiJobConnection.SettingsProperty);
    }

    [Fact]
    public async Task Publish_WithADisabledConnection_ShouldThrowAndPublishNothing()
    {
        await InitializeAsync();

        var name = $"conn-{Guid.NewGuid():N}";

        await SeedConnectionAsync(name, "unused", ProjectDefaults.DefaultProjectId, isEnabled: false);

        var (job, occurrence) = await SeedAiJobAsync(AiJobConnection.JobName, name);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        var act = () => _serviceProvider.GetRequiredService<IRabbitMQPublisher>().PublishJobAsync(job, occurrence.CorrelationId);

        await act.Should().ThrowAsync<AiConnectionException>();
        (await rabbit.GetAsync()).Should().BeNull();
    }

    private async Task SeedConnectionAsync(string name, string key, int projectId, bool isEnabled = true)
    {
        var db = GetDbContext();
        var cipher = _serviceProvider.GetRequiredService<ISecretCipher>();
        var secretName = $"{name}-key";
        var (encrypted, keyId) = cipher.Encrypt(key, ISecretCipher.ContextFor(projectId, secretName));

        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = secretName, EncryptedValue = encrypted, KeyId = keyId });
        db.AiConnections.Add(new AiConnection
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Name = name,
            Provider = AiConnectionProvider.Anthropic,
            DefaultModel = "test-model",
            SecretName = secretName,
            IsEnabled = isEnabled
        });

        await db.SaveChangesAsync();
    }

    private async Task<(ScheduledJob Job, JobOccurrence Occurrence)> SeedAiJobAsync(string jobName, string connection)
    {
        var job = await SeedScheduledJobAsync(jobName, workerId: $"w{Guid.NewGuid():N}");

        job.JobData = JsonSerializer.Serialize(new { connection, prompt = "hi" });
        job.RoutingPattern = $"aiit{Guid.NewGuid():N}.*";

        await GetDbContext().ScheduledJobs.Where(j => j.Id == job.Id)
                            .ExecuteUpdateAsync(s => s.SetProperty(j => j.JobData, job.JobData).SetProperty(j => j.RoutingPattern, job.RoutingPattern));

        return (job, await SeedJobOccurrenceAsync(job.Id, job.JobNameInWorker, JobOccurrenceStatus.Queued));
    }
}
