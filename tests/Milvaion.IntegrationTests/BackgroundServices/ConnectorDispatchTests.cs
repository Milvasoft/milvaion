using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Connectors;
using Milvaion.Application.Interfaces.RabbitMQ;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Domain;
using Milvaion.IntegrationTests.ControllersTests;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Connector jobs through the real publisher: the request and its secrets are in the worker's message and nowhere else.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class ConnectorDispatchTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private const string _input = """{"channel":"#ops","text":"hi"}""";

    [Fact]
    public async Task Publish_ShouldBuildTheRequestInTheWorkersCopyOnly()
    {
        await InitializeAsync();

        var (name, token) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId);
        var (job, occurrence) = await SeedJobAsync(ConnectorJobData.Create(name, "sendMessage", 1, JsonNode.Parse(_input)));

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        (await Publisher.PublishJobAsync(job, occurrence.CorrelationId)).Should().BeTrue();

        var data = JsonNode.Parse(JsonDocument.Parse(await rabbit.GetAsync()).RootElement.GetProperty("jobData").GetString())!;

        data["url"]!.GetValue<string>().Should().Be("https://slack.com/api/chat.postMessage");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be(token);
        data["body"]!["content"]!["text"]!.GetValue<string>().Should().Be("hi");
        data["connector"].Should().BeNull();

        (await GetDbContext().ScheduledJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id)).JobData.Should().NotContain(token).And.NotContain("slack.com");
        (await _serviceProvider.GetRequiredService<ISecretTemplateStore>().GetAsync(occurrence.CorrelationId)).Should().Be(job.JobData);
    }

    [Theory]
    [InlineData("instagram", "replyToComment", """{"commentId":"180","message":"Thanks!"}""", "https://graph.facebook.com/v21.0/180/replies")]
    [InlineData("gmail", "listMessages", """{"query":"is:unread"}""", "https://gmail.googleapis.com/gmail/v1/users/me/messages")]
    [InlineData("notion", "createPage", """{"parent":{"page_id":"p1"},"properties":{}}""", "https://api.notion.com/v1/pages")]
    [InlineData("stripe", "createCustomer", """{"email":"a@b.com"}""", "https://api.stripe.com/v1/customers")]
    public async Task Publish_OfAnApp_ShouldSendItsTokenToItsOwnHost(string connector, string action, string input, string url)
    {
        await InitializeAsync();

        var (name, token) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId, connector: connector);
        var (job, occurrence) = await SeedJobAsync(ConnectorJobData.Create(name, action, 1, JsonNode.Parse(input)));

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        (await Publisher.PublishJobAsync(job, occurrence.CorrelationId)).Should().BeTrue();

        var data = JsonNode.Parse(JsonDocument.Parse(await rabbit.GetAsync()).RootElement.GetProperty("jobData").GetString())!;

        data["url"]!.GetValue<string>().Should().Be(url);
        data["followRedirects"]!.GetValue<bool>().Should().BeFalse();
        data["authentication"]!["type"]!.GetValue<string>().Should().Be("Bearer");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be(token);
        (await GetDbContext().ScheduledJobs.AsNoTracking().SingleAsync(j => j.Id == job.Id)).JobData.Should().NotContain(token);
    }

    [Fact]
    public async Task Publish_OfASignedInConnection_ShouldSendOnlyTheAccessToken()
    {
        await InitializeAsync();

        var db = GetDbContext();
        var cipher = _serviceProvider.GetRequiredService<ISecretCipher>();
        var connection = new ConnectorConnection
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"conn-{Guid.NewGuid():N}",
            ConnectorKey = "gmail",
            Auth = "signIn",
            Settings = [],
            IsEnabled = true
        };
        var secretName = Milvaion.Infrastructure.Services.Connectors.ConnectorOAuthService.SecretNameOf(connection);
        var (encrypted, keyId) = cipher.Encrypt("refresh-secret", ISecretCipher.ContextFor(connection.ProjectId, secretName));

        connection.Secrets = new() { ["refreshToken"] = secretName };
        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = connection.ProjectId, Name = secretName, EncryptedValue = encrypted, KeyId = keyId });
        db.ConnectorConnections.Add(connection);
        await db.SaveChangesAsync();

        // A token the server got earlier, still valid: nothing is sent to Google.
        var (cached, cachedKey) = cipher.Encrypt("access-now", $"milvaion-connector-token:{connection.Id:N}");
        await _serviceProvider.GetRequiredService<Milvaion.Application.Interfaces.Coordination.IKeyValueStore>().SetAsync($"connector-oauth:token:{connection.Id}", $"{cachedKey}|{cached}", TimeSpan.FromMinutes(5));

        var data = await PublishAsync(ConnectorJobData.Create(connection.Name, "listMessages", 1, JsonNode.Parse("""{"query":"is:unread"}""")));

        data["authentication"]!["type"]!.GetValue<string>().Should().Be("Bearer");
        data["authentication"]!["credential"]!.GetValue<string>().Should().Be("access-now");
        data.ToJsonString().Should().NotContain("refresh-secret");
    }

    [Fact]
    public async Task Publish_OfAConnectionThatIsNotSignedIn_ShouldPublishNothing()
    {
        await InitializeAsync();

        var db = GetDbContext();
        var name = $"conn-{Guid.NewGuid():N}";

        db.ConnectorConnections.Add(new ConnectorConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = name, ConnectorKey = "gmail", Auth = "signIn", Settings = [], Secrets = [], IsEnabled = true });
        await db.SaveChangesAsync();

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "listMessages", 1, JsonNode.Parse("{}")), "*not signed in*");
    }

    [Fact]
    public async Task Publish_OfWhatsAppWithoutItsPhoneNumber_ShouldPublishNothing()
    {
        await InitializeAsync();

        var (name, _) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId, connector: "whatsapp");

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "sendText", 1, JsonNode.Parse("""{"to":"905551112233","text":"hi"}""")), "*Phone number id*");
    }

    [Theory]
    [InlineData("sendMessage", """{"channel":"#ops","text":"{{secret:other}}"}""", "*secret reference*")]
    [InlineData("sendMessage", """{"channel":"#ops","text":"hi","url":"https://evil.com"}""", "*not known*")]
    [InlineData("sendMessage", """{"channel":"#ops"}""", "*text is required*")]
    [InlineData("noSuchAction", """{}""", "*no action*")]
    public async Task Publish_OfAnInvalidCall_ShouldPublishNothing(string action, string input, string message)
    {
        await InitializeAsync();

        var (name, _) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId);

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, action, 1, JsonNode.Parse(input)), message);
    }

    [Fact]
    public async Task Publish_OfAnUnknownVersion_ShouldPublishNothing()
    {
        await InitializeAsync();

        var (name, _) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId);

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "sendMessage", 99, JsonNode.Parse(_input)), "*version 99*");
    }

    [Fact]
    public async Task Publish_WithADisabledConnection_ShouldPublishNothing()
    {
        await InitializeAsync();

        var (name, _) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId, isEnabled: false);

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "sendMessage", 1, JsonNode.Parse(_input)), "*is disabled*");
    }

    [Fact]
    public async Task Publish_ShouldNotUseAConnectionOfAnotherProject()
    {
        await InitializeAsync();

        var db = GetDbContext();
        var other = new Project { Slug = $"p{Guid.NewGuid():N}"[..20], Name = "Other", CreationDate = DateTime.UtcNow, CreatorUserName = "test" };
        db.Projects.Add(other);
        await db.SaveChangesAsync();

        var (name, _) = await SeedConnectionAsync(other.Id);

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "sendMessage", 1, JsonNode.Parse(_input)), "*no connector connection*");
    }

    [Fact]
    public async Task Publish_OfAnImportedConnector_ShouldGoToTheAddressOfTheConnection()
    {
        await InitializeAsync();

        var key = $"imp-{Guid.NewGuid():N}";
        var (name, token) = await SeedConnectionAsync(ProjectDefaults.DefaultProjectId, connector: key, baseUrl: "https://mine.example.com");
        var db = GetDbContext();

        foreach (var version in new[] { 1, 2 })
        {
            db.Connectors.Add(new Connector
            {
                Id = Guid.CreateVersion7(),
                ProjectId = ProjectDefaults.DefaultProjectId,
                Key = key,
                Name = "Imported",
                Version = version,
                Definition = """{"baseUrl":"https://elsewhere.example.com","auth":[{"key":"token","type":"bearer","credential":"${secret.token}","secrets":[{"name":"token"}]}],"actions":[{"name":"go","inputSchema":{"type":"object"},"request":{"method":"GET","path":"/vNUMBER"}}]}""".Replace("NUMBER", version.ToString())
            });
        }

        await db.SaveChangesAsync();

        (await PublishAsync(ConnectorJobData.Create(name, "go", 1, null)))["url"]!.GetValue<string>().Should().Be("https://mine.example.com/v1");

        var newest = await PublishAsync("""{"connector":{"connection":"NAME","action":"go"}}""".Replace("NAME", name));
        newest["url"]!.GetValue<string>().Should().Be("https://mine.example.com/v2");
        newest["authentication"]!["credential"]!.GetValue<string>().Should().Be(token);

        // Without an address of its own the connection goes nowhere.
        await GetDbContext().ConnectorConnections.Where(c => c.Name == name).ExecuteUpdateAsync(s => s.SetProperty(c => c.BaseUrl, (string)null));

        await ShouldNotBePublishedAsync(ConnectorJobData.Create(name, "go", 1, null), "*base URL*");
    }

    private IRabbitMQPublisher Publisher => _serviceProvider.GetRequiredService<IRabbitMQPublisher>();

    private async Task<JsonNode> PublishAsync(string jobData)
    {
        var (job, occurrence) = await SeedJobAsync(jobData);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        (await Publisher.PublishJobAsync(job, occurrence.CorrelationId)).Should().BeTrue();

        return JsonNode.Parse(JsonDocument.Parse(await rabbit.GetAsync()).RootElement.GetProperty("jobData").GetString());
    }

    private async Task ShouldNotBePublishedAsync(string jobData, string message)
    {
        var (job, occurrence) = await SeedJobAsync(jobData);

        await using var rabbit = await RabbitQueue.BindAsync(_factory, job);

        var act = () => Publisher.PublishJobAsync(job, occurrence.CorrelationId);

        await act.Should().ThrowAsync<ConnectorException>().WithMessage(message);
        (await rabbit.GetAsync()).Should().BeNull();
    }

    private async Task<(string Name, string Token)> SeedConnectionAsync(int projectId, bool isEnabled = true, string connector = "slack", string baseUrl = null)
    {
        var db = GetDbContext();
        var name = $"conn-{Guid.NewGuid():N}";
        var token = $"token-{Guid.NewGuid():N}";
        var secretName = $"{name}-key";
        var (encrypted, keyId) = _serviceProvider.GetRequiredService<ISecretCipher>().Encrypt(token, ISecretCipher.ContextFor(projectId, secretName));

        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = secretName, EncryptedValue = encrypted, KeyId = keyId });
        db.ConnectorConnections.Add(new ConnectorConnection
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Name = name,
            ConnectorKey = connector,
            BaseUrl = baseUrl,
            Auth = "token",
            Secrets = new() { ["token"] = secretName },
            IsEnabled = isEnabled
        });

        await db.SaveChangesAsync();

        return (name, token);
    }

    private async Task<(ScheduledJob Job, JobOccurrence Occurrence)> SeedJobAsync(string jobData)
    {
        var job = await SeedScheduledJobAsync(ConnectorJobData.JobName, workerId: $"w{Guid.NewGuid():N}");

        job.JobData = jobData;
        job.RoutingPattern = $"conit{Guid.NewGuid():N}.*";

        await GetDbContext().ScheduledJobs.Where(j => j.Id == job.Id)
                            .ExecuteUpdateAsync(s => s.SetProperty(j => j.JobData, job.JobData).SetProperty(j => j.RoutingPattern, job.RoutingPattern));

        return (job, await SeedJobOccurrenceAsync(job.Id, job.JobNameInWorker, JobOccurrenceStatus.Queued));
    }
}
