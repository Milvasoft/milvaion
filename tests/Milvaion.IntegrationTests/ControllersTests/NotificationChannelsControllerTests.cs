using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Json;
using WireMock.RequestBuilders;
using WireMock.Server;
using Xunit.Abstractions;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Channels managed through the API. Messages go to a local fake server only.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for NotificationChannelsController.")]
public class NotificationChannelsControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/notificationchannels";
    private const string _key = "not-a-real-webhook-key";

    private readonly WireMockServer _server = WireMockServer.Start();

    private INotificationChannelRegistry Registry => _factory.Services.GetRequiredService<INotificationChannelRegistry>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Registry.InvalidateAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Registry.InvalidateAsync();

        _server.Stop();
        _server.Dispose();
    }

    [Fact]
    public async Task Secrets_ShouldBeStoredEncryptedAndNeverReturned()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Channel());

        (await admin.GetStringAsync(_baseUrl)).Should().NotContain(_key).And.Contain(id.ToString());
        (await GetDbContext().NotificationChannels.AsNoTracking().SingleAsync()).EncryptedSettings.Should().NotContain(_key);

        // An update without the address keeps it.
        (await SendAsync(await admin.PutAsJsonAsync($"{_baseUrl}/channel", Channel(id: id, webhookUrl: null)))).IsSuccess.Should().BeTrue();
        (await Registry.GetAllAsync()).Single().Settings.WebhookUrl.Should().Contain(_key);
    }

    [Fact]
    public async Task Changes_ShouldApplyWithoutARestart()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Channel());
        (await Registry.FindAsync("OPS", null)).Should().NotBeNull();

        await admin.PutAsJsonAsync($"{_baseUrl}/channel", Channel(id: id, enabled: false));
        (await Registry.FindAsync("ops", null)).Should().BeNull();

        await admin.DeleteAsync($"{_baseUrl}/channel?channelId={id}");
        (await Registry.GetAllAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task List_ShouldShowConfigurationChannelsReadOnlyToWhoMaySeeGlobalChannels()
    {
        var admin = await ArrangeAsync();

        var list = (await admin.GetFromJsonAsync<Response<NotificationChannelListDto>>(_baseUrl)).Data;

        list.ConfiguredChannels.Select(c => c.Name).Should().Equal("Email", "Slack", "Teams", "GoogleChat", "Crewhall", "InternalNotification");
        list.ConfiguredChannels.Single(c => c.Name == "InternalNotification").AlwaysOn.Should().BeTrue();
        list.ConfiguredChannels.Should().OnlyContain(c => c.Name == "InternalNotification" || !c.Enabled);

        // Only names leave the server, never the settings that hold the keys.
        var body = await admin.GetStringAsync(_baseUrl);
        var configured = body[body.IndexOf("\"configuredChannels\"", StringComparison.Ordinal)..];
        configured.Should().NotContainAny("webhookUrl", "senderPassword", "senderEmail", "smtpHost", "chats", "spaces");

        // Read-only and secret-free, so a caller who may only list channels sees them too, with no secret field either.
        await SeedUserWithPermissionsAsync("channelviewer", permissions: PermissionCatalog.NotificationChannelManagement.List);
        var viewer = await _factory.CreateClient().LoginAsync("channelviewer");

        (await viewer.GetFromJsonAsync<Response<NotificationChannelListDto>>(_baseUrl)).Data.ConfiguredChannels.Select(c => c.Name)
            .Should().Equal("Email", "Slack", "Teams", "GoogleChat", "Crewhall", "InternalNotification");

        var viewerBody = await viewer.GetStringAsync(_baseUrl);
        viewerBody[viewerBody.IndexOf("\"configuredChannels\"", StringComparison.Ordinal)..]
            .Should().NotContainAny("webhookUrl", "senderPassword", "senderEmail", "smtpHost", "chats", "spaces");
    }

    [Fact]
    public async Task ProjectChannel_ShouldCarryOnlyItsProject()
    {
        var admin = await ArrangeAsync();

        (await admin.GetStringAsync(_baseUrl)).Should().Contain("\"name\":\"Default\"");
        (await SendAsync(await admin.PostAsJsonAsync($"{_baseUrl}/channel", Channel(projectId: 999999)))).IsSuccess.Should().BeFalse();

        await CreateAsync(admin, Channel(projectId: 1));

        (await Registry.FindAsync("ops", 1)).Should().NotBeNull();
        (await Registry.FindAsync("ops", 2)).Should().BeNull();
        (await Registry.FindAsync("ops", null)).Should().BeNull();
    }

    [Fact]
    public async Task Create_WithTakenOrReservedName_ShouldBeRefused()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Channel());

        (await SendAsync(await admin.PostAsJsonAsync($"{_baseUrl}/channel", Channel(name: "OPS")))).IsSuccess.Should().BeFalse();
        (await SendAsync(await admin.PostAsJsonAsync($"{_baseUrl}/channel", Channel(name: "Slack")))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Change_WithoutPermission_ShouldBeForbidden()
    {
        await SeedUserWithPermissionsAsync("channelreader", permissions: PermissionCatalog.NotificationChannelManagement.List);
        var client = await _factory.CreateClient().LoginAsync("channelreader");

        (await client.GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"{_baseUrl}/channel", Channel())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync($"{_baseUrl}/channel", Channel())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync($"{_baseUrl}/channel?channelId={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Test_OfDisabledChannel_ShouldSendWithoutEchoingTheAnswer()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Channel(enabled: false));

        var body = await TestAsync(admin, id);

        body.Should().Contain("\"Sent\"").And.NotContain("top-secret").And.NotContain(_key);
        _server.LogEntries.Should().ContainSingle();
    }

    [Theory]
    [InlineData(500)]
    [InlineData(302)]
    public async Task Test_ThatFails_ShouldReturnAFixedOutcome(int status)
    {
        var admin = await ArrangeAsync();

        _server.Given(Request.Create().WithPath("/other").UsingPost())
               .RespondWith(WireResponse.Create().WithStatusCode(status).WithHeader("Location", $"{_server.Url}/hook").WithBody("top-secret-answer"));

        var body = await TestAsync(admin, await CreateAsync(admin, Channel(path: "other")));

        // One request: a redirect is not followed.
        body.Should().Contain("\"Failed\"").And.NotContain("top-secret");
        _server.LogEntries.Should().ContainSingle();
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    public async Task Test_OfProjectChannel_ShouldNotReachTheServersOwnNetwork(string host)
    {
        var admin = await ArrangeAsync();
        var url = $"http://{host}:{_server.Port}/hook";

        (await TestAsync(admin, await CreateAsync(admin, Channel(name: "project", projectId: 1, webhookUrl: url)))).Should().Contain("\"Failed\"");
        _server.LogEntries.Should().BeEmpty();

        // A global channel is a super admin's, who may.
        (await TestAsync(admin, await CreateAsync(admin, Channel(name: "global", webhookUrl: url)))).Should().Contain("\"Sent\"");
    }

    [Fact]
    public async Task Test_WithoutPermission_ShouldBeForbidden()
    {
        await SeedUserWithPermissionsAsync("channeltester", permissions: PermissionCatalog.NotificationChannelManagement.List);
        var client = await _factory.CreateClient().LoginAsync("channeltester");

        (await client.PostAsJsonAsync($"{_baseUrl}/channel/test", new { channelId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<string> TestAsync(HttpClient client, Guid id)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/channel/test", new { channelId = id })).Content.ReadAsStringAsync();

    private async Task<HttpClient> ArrangeAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        _server.Given(Request.Create().WithPath("/hook").UsingPost()).RespondWith(WireResponse.Create().WithStatusCode(200).WithBody("top-secret-answer"));

        return await _factory.CreateClient().LoginAsync();
    }

    private object Channel(string name = "ops", bool enabled = true, Guid? id = null, string webhookUrl = "default", string path = "hook", int? projectId = null) => new
    {
        id = id ?? Guid.Empty,
        type = 7,
        name,
        enabled,
        projectId,
        settings = new { webhookUrl = webhookUrl == "default" ? $"{_server.Url}/{path}?key={_key}" : webhookUrl }
    };

    private static async Task<Guid> CreateAsync(HttpClient client, object channel)
    {
        var response = await SendAsync(await client.PostAsJsonAsync($"{_baseUrl}/channel", channel));

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        return response.Data;
    }

    private static Task<Response<Guid>> SendAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<Response<Guid>>();
}
