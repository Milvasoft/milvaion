using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Features.NotificationChannels;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Domain.JsonModels;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Alerting;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Core.Helpers;
using Milvasoft.Identity.Abstract;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using WireMock.RequestBuilders;
using WireMock.Server;
using Xunit.Abstractions;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Cross-project leakage tests (docs/githubdocs/PROJECTS-DESIGN.md, "Security Risks and Tests").
/// </summary>
/// <remarks>
/// Two projects hold the same kinds of data, each tagged with a marker string that appears nowhere else: the Default
/// project (<see cref="_alphaMarker"/>) and a second project, beta (<see cref="_betaMarker"/>). Every read endpoint
/// and every read-only MCP tool is called as a caller of one project, and the response must never contain the other
/// project's marker. Each test also checks that the caller does see its own data, so an empty response cannot pass
/// for isolation.
/// <list type="bullet">
/// <item><c>alice</c> has the read permissions through a global role: they apply in the Default project only.</item>
/// <item><c>bob</c> has no global permissions and is a member of beta through a project role.</item>
/// </list>
/// </remarks>
[Collection(nameof(ProjectsTestCollection))]
[Trait("Controller Integration Tests", "Cross-project isolation.")]
public class ProjectIsolationTests(ProjectsWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0";
    private const string _alphaMarker = "ALPHAMARK";
    private const string _betaMarker = "BETAMARK";
    private const string _betaSlug = "beta";
    private const string _globalMarker = "GLOBALMARK";

    private static readonly string[] _readPermissions =
    [
        PermissionCatalog.ScheduledJobManagement.List,
        PermissionCatalog.ScheduledJobManagement.Detail,
        PermissionCatalog.ScheduledJobManagement.Trigger,
        PermissionCatalog.ScheduledJobManagement.Delete,
        PermissionCatalog.WorkflowManagement.List,
        PermissionCatalog.WorkflowManagement.Detail,
        PermissionCatalog.WorkflowManagement.Create,
        PermissionCatalog.FailedOccurrenceManagement.List,
        PermissionCatalog.FailedOccurrenceManagement.Detail,
        PermissionCatalog.ExclusionCalendarManagement.List,
        PermissionCatalog.ExclusionCalendarManagement.Detail,
        PermissionCatalog.ExclusionCalendarManagement.Create,
        PermissionCatalog.SecretManagement.List,
        PermissionCatalog.SecretManagement.Create,
        PermissionCatalog.ApiKeyManagement.List,
        PermissionCatalog.ApiKeyManagement.Detail,
        PermissionCatalog.ApiKeyManagement.Create,
        PermissionCatalog.ActivityLogManagement.List,
        PermissionCatalog.WorkerManagement.List,
        PermissionCatalog.NotificationChannelManagement.List,
        PermissionCatalog.NotificationChannelManagement.Create,
        PermissionCatalog.NotificationChannelManagement.Update,
        PermissionCatalog.NotificationChannelManagement.Delete,
    ];

    private sealed record ProjectData(int ProjectId, Guid JobId, Guid OccurrenceId, Guid FailedOccurrenceId, Guid WorkflowId, Guid RunId, Guid CalendarId, Guid ReportId, int ApiKeyId)
    {
        public IEnumerable<string> Ids => [JobId.ToString(), OccurrenceId.ToString(), FailedOccurrenceId.ToString(), WorkflowId.ToString(), RunId.ToString(), CalendarId.ToString(), ReportId.ToString()];
    }

    private ProjectData _alpha;
    private ProjectData _beta;
    private Guid _alphaChannel;
    private Guid _betaChannel;
    private Guid _globalChannel;

    /// <summary>Receives what the seeded webhook channels send.</summary>
    private readonly WireMockServer _hooks = WireMockServer.Start();

    private INotificationChannelRegistry Channels => _factory.Services.GetRequiredService<INotificationChannelRegistry>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        var db = GetDbContext();

        var beta = new Project { Slug = _betaSlug, Name = "Beta", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };
        db.Projects.Add(beta);
        await db.SaveChangesAsync();

        _alpha = await SeedProjectDataAsync(db, ProjectDefaults.DefaultProjectId, _alphaMarker);
        _beta = await SeedProjectDataAsync(db, beta.Id, _betaMarker);

        await SeedCallersAsync(db, beta.Id);

        _alphaChannel = await SeedChannelAsync(db, ProjectDefaults.DefaultProjectId, _alphaMarker);
        _betaChannel = await SeedChannelAsync(db, beta.Id, _betaMarker);
        _globalChannel = await SeedChannelAsync(db, null, _globalMarker);

        await Channels.InvalidateAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Channels.InvalidateAsync();

        _hooks.Stop();
        _hooks.Dispose();
    }

    #region Generated leakage checks

    /// <summary>
    /// Every read endpoint of project data. Detail endpoints are called with the ids of both projects.
    /// </summary>
    private static IEnumerable<(string Method, string Path)> ReadRequests(ProjectData own, ProjectData other)
    {
        yield return ("PATCH", "jobs");
        yield return ("PATCH", "jobs/occurrences/list");
        yield return ("PATCH", "jobs/occurrences");
        yield return ("GET", "jobs/tags");
        yield return ("GET", "jobs/upcoming");
        yield return ("GET", "jobs/logs");
        yield return ("GET", "jobs/logs/summary");
        yield return ("PATCH", "jobs/occurrences/failed");
        yield return ("PATCH", "workflows");
        yield return ("PATCH", "workflows/runs");
        yield return ("PATCH", "exclusioncalendars");
        yield return ("PATCH", "secrets");
        yield return ("PATCH", "metricreports");
        yield return ("GET", "metricreports/latest?MetricType=FailureRate");
        yield return ("PATCH", "apikeys");
        yield return ("PATCH", "activitylogs");
        yield return ("GET", "dashboard");
        yield return ("PATCH", "workers");
        yield return ("GET", "notificationchannels");

        foreach (var data in new[] { own, other })
        {
            yield return ("GET", $"jobs/job?JobId={data.JobId}");
            yield return ("GET", $"jobs/occurrences/occurrence?OccurrenceId={data.OccurrenceId}");
            yield return ("GET", $"jobs/logs?OccurrenceId={data.OccurrenceId}");
            yield return ("GET", $"jobs/logs?JobId={data.JobId}");
            yield return ("GET", $"jobs/logs/summary?JobId={data.JobId}");
            yield return ("GET", $"jobs/occurrences/occurrence/failed?FailedOccurrenceId={data.FailedOccurrenceId}");
            yield return ("GET", $"workflows/workflow?WorkflowId={data.WorkflowId}");
            yield return ("GET", $"workflows/runs/run?RunId={data.RunId}");
            yield return ("GET", $"workflows/workflow/triggers?WorkflowId={data.WorkflowId}");
            yield return ("GET", $"workflows/workflow/diff?WorkflowId={data.WorkflowId}&From=published&To=published");
            yield return ("GET", $"exclusioncalendars/calendar?CalendarId={data.CalendarId}");
            yield return ("GET", $"metricreports?Id={data.ReportId}");
            yield return ("GET", $"apikeys/apiKey?ApiKeyId={data.ApiKeyId}");
        }
    }

    [Fact]
    public async Task MemberOfBeta_SeesNothingOfTheDefaultProject_OnAnyReadEndpoint()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var combined = await AssertNoForeignMarkerAsync(bob, ReadRequests(_beta, _alpha), _alphaMarker);

        combined.Should().Contain(_betaMarker, "bob must see beta's data, or the check above proves nothing");
    }

    [Fact]
    public async Task DefaultProjectUser_SeesNothingOfBeta_OnAnyReadEndpoint()
    {
        var alice = await _factory.CreateClient().LoginAsync("alice");

        var combined = await AssertNoForeignMarkerAsync(alice, ReadRequests(_alpha, _beta), _betaMarker);

        combined.Should().Contain(_alphaMarker);
    }

    [Fact]
    public async Task BetaApiKey_SeesNothingOfTheDefaultProject_OnAnyReadEndpoint()
    {
        var key = await CreateApiKeyInBetaAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(MessageConstant.ApiKey, key);

        var combined = await AssertNoForeignMarkerAsync(client, ReadRequests(_beta, _alpha), _alphaMarker);

        combined.Should().Contain(_betaMarker);
    }

    [Fact]
    public async Task McpReadTools_ForBeta_ReturnNothingOfTheDefaultProject()
    {
        var key = await CreateApiKeyInBetaAsync();

        var toolsResponse = await PostMcpAsync(key, """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
        var tools = ParseTools(toolsResponse);

        tools.Should().NotBeEmpty();

        var readTools = tools.Where(t => Regex.IsMatch(t.Name, "^(get|list|search|summarize)_")).ToList();
        var combined = new StringBuilder();
        var id = 2;

        foreach (var (name, required) in readTools)
        {
            // Required arguments are filled with ids of the Default project: a beta caller must not reach them.
            foreach (var arguments in ArgumentSets(required, _alpha))
            {
                var call = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id++, method = "tools/call", @params = new { name, arguments } });
                var body = await PostMcpAsync(key, call);

                body.Should().NotContain(_alphaMarker, $"MCP tool {name} with {JsonSerializer.Serialize(arguments)} must not return the Default project's data");
                combined.Append(body);
            }

            // And once with beta's own ids, so the run proves the tools do return data.
            foreach (var arguments in ArgumentSets(required, _beta))
                combined.Append(await PostMcpAsync(key, JsonSerializer.Serialize(new { jsonrpc = "2.0", id = id++, method = "tools/call", @params = new { name, arguments } })));
        }

        combined.ToString().Should().Contain(_betaMarker);
    }

    #endregion

    #region Direct access, writes and tampering

    [Fact]
    public async Task MemberOfBeta_CannotChangeOrDeleteTheDefaultProjectsData()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var trigger = await bob.PostAsJsonAsync($"{_baseUrl}/jobs/job/trigger", new { JobId = _alpha.JobId, Reason = "cross-project" });
        var delete = await bob.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{_baseUrl}/jobs/job") { Content = JsonContent.Create(new { JobId = _alpha.JobId }) });
        var deleteOccurrences = await bob.SendAsync(new HttpRequestMessage(HttpMethod.Delete, $"{_baseUrl}/jobs/occurrences/occurrence")
        {
            Content = JsonContent.Create(new { OccurrenceIdList = new[] { _alpha.OccurrenceId, _beta.OccurrenceId } })
        });

        (await IsSuccessAsync(trigger)).Should().BeFalse();
        (await IsSuccessAsync(delete)).Should().BeFalse();
        deleteOccurrences.StatusCode.Should().Be(HttpStatusCode.OK);

        var db = GetDbContext();

        (await db.ScheduledJobs.AnyAsync(j => j.Id == _alpha.JobId)).Should().BeTrue("bob cannot delete another project's job");
        (await db.JobOccurrences.CountAsync(o => o.JobId == _alpha.JobId)).Should().Be(1, "bob cannot trigger another project's job");
        (await db.JobOccurrences.AnyAsync(o => o.Id == _alpha.OccurrenceId)).Should().BeTrue("a bulk delete only touches the caller's project");
        (await db.JobOccurrences.AnyAsync(o => o.Id == _beta.OccurrenceId)).Should().BeFalse("bob's own occurrence is deleted");
    }

    [Theory]
    [InlineData("bob", "beta")]
    [InlineData("alice", "default")]
    public async Task ChannelList_ShouldShowOnlyTheProjectsOwn(string userName, string slug)
    {
        var client = await LoginInProjectAsync(userName, slug);

        var body = await client.GetStringAsync($"{_baseUrl}/notificationchannels");

        var (own, other) = slug == _betaSlug ? (_betaMarker, _alphaMarker) : (_alphaMarker, _betaMarker);
        body.Should().Contain(own).And.NotContain(other).And.NotContain(_globalMarker).And.Contain("\"canManageAllProjects\":false");

        // The project picker must not list other projects either.
        body.Should().NotContain(slug == _betaSlug ? "\"Default\"" : "\"Beta\"");
    }

    [Fact]
    public async Task ChannelList_ShouldShowEverythingToASuperAdmin()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await _factory.CreateClient().LoginAsync();

        (await root.GetStringAsync($"{_baseUrl}/notificationchannels")).Should().Contain(_alphaMarker).And.Contain(_betaMarker).And.Contain(_globalMarker);
    }

    [Theory]
    [InlineData("alpha")]
    [InlineData("global")]
    public async Task ChannelOfAnotherProject_ShouldNotBeChangedDeletedOrTested(string target)
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);
        var id = target == "global" ? _globalChannel : _alphaChannel;
        var before = await GetDbContext().NotificationChannels.AsNoTracking().SingleAsync(c => c.Id == id);

        var update = await bob.PutAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(id: id, name: "Taken over"));
        var delete = await bob.DeleteAsync($"{_baseUrl}/notificationchannels/channel?channelId={id}");
        var test = await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel/test", new { channelId = id });

        (await IsSuccessAsync(update)).Should().BeFalse();
        (await IsSuccessAsync(delete)).Should().BeFalse();
        (await IsSuccessAsync(test)).Should().BeFalse();

        var after = await GetDbContext().NotificationChannels.AsNoTracking().SingleAsync(c => c.Id == id);
        after.Name.Should().Be(before.Name);
        after.EncryptedSettings.Should().Be(before.EncryptedSettings);
        _hooks.LogEntries.Should().BeEmpty("nothing may be sent through it");
    }

    [Fact]
    public async Task ChannelCreate_ShouldLandInTheOwnProjectOnly()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        (await IsSuccessAsync(await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(projectId: null)))).Should().BeFalse("a global channel needs a super admin");
        (await IsSuccessAsync(await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(projectId: ProjectDefaults.DefaultProjectId)))).Should().BeFalse();

        // The name of another project's channel is free here, so it tells nothing about that project.
        var own = await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(projectId: _beta.ProjectId, name: $"{_alphaMarker} channel"));
        (await IsSuccessAsync(own)).Should().BeTrue(await own.Content.ReadAsStringAsync());

        (await GetDbContext().NotificationChannels.AsNoTracking().CountAsync(c => c.ProjectId == _beta.ProjectId)).Should().Be(2);
    }

    [Fact]
    public async Task OwnChannel_ShouldBeChangedTestedAndDeleted()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var update = await bob.PutAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(id: _betaChannel, name: "Renamed"));
        var test = await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel/test", new { channelId = _betaChannel });

        (await IsSuccessAsync(update)).Should().BeTrue(await update.Content.ReadAsStringAsync());
        (await test.Content.ReadAsStringAsync()).Should().Contain("\"Sent\"");
        _hooks.LogEntries.Should().ContainSingle();

        (await IsSuccessAsync(await bob.DeleteAsync($"{_baseUrl}/notificationchannels/channel?channelId={_betaChannel}"))).Should().BeTrue();
    }

    [Fact]
    public async Task Alerts_ShouldReachOnlyTheChannelsOfTheirProject()
    {
        var options = new AlertingOptions { Alerts = new() { [AlertType.JobAutoDisabled] = new AlertConfig { Routes = [ChannelName(_alphaMarker), ChannelName(_betaMarker), ChannelName(_globalMarker)] } } };
        var notifier = ActivatorUtilities.CreateInstance<AlertNotifier>(_serviceProvider, Options.Create(options), Array.Empty<IAlertChannel>(), new NoRuntimeRules());

        async Task<IEnumerable<string>> SendAsync(int? projectId)
        {
            _hooks.ResetLogEntries();

            await notifier.SendAsync(AlertType.JobAutoDisabled, new AlertPayload { Title = "T", Message = "M", ProjectId = projectId });

            return _hooks.LogEntries.Select(e => e.RequestMessage.Path.TrimStart('/'));
        }

        // Routed by name, and only once although the project channel would get it anyway.
        (await SendAsync(_beta.ProjectId)).Should().BeEquivalentTo([_betaMarker, _globalMarker]);
        (await SendAsync(_alpha.ProjectId)).Should().BeEquivalentTo([_alphaMarker, _globalMarker]);
        (await SendAsync(null)).Should().BeEquivalentTo([_globalMarker]);
    }

    [Fact]
    public async Task Alerts_WithoutARoute_ShouldStillReachTheChannelsOfTheirProject()
    {
        var options = new AlertingOptions { DefaultChannel = null };
        var notifier = ActivatorUtilities.CreateInstance<AlertNotifier>(_serviceProvider, Options.Create(options), Array.Empty<IAlertChannel>(), new NoRuntimeRules());

        await notifier.SendAsync(AlertType.JobMisfired, new AlertPayload { Title = "T", Message = "M", ProjectId = _beta.ProjectId });
        _hooks.LogEntries.Should().ContainSingle().Which.RequestMessage.Path.Should().Be($"/{_betaMarker}");

        _hooks.ResetLogEntries();
        await notifier.SendAsync(AlertType.JobMisfired, new AlertPayload { Title = "T", Message = "M" });
        _hooks.LogEntries.Should().BeEmpty();

        options.Alerts[AlertType.JobMisfired] = new AlertConfig { Enabled = false };
        await notifier.SendAsync(AlertType.JobMisfired, new AlertPayload { Title = "T", Message = "M", ProjectId = _beta.ProjectId });
        _hooks.LogEntries.Should().BeEmpty("a disabled alert is sent nowhere");
    }

    [Fact]
    public async Task ApiKeyClaimsInAnExternalToken_ShouldNotChooseTheProject()
    {
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var key = new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa) { KeyId = Guid.NewGuid().ToString("N") };
        var jwk = Microsoft.IdentityModel.Tokens.JsonWebKeyConverter.ConvertFromRSASecurityKey(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(rsa.ExportParameters(false)) { KeyId = key.KeyId });
        using var idp = WireMockServer.Start();

        idp.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet()).RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { issuer = idp.Url, jwks_uri = $"{idp.Url}/keys", authorization_endpoint = $"{idp.Url}/a", token_endpoint = $"{idp.Url}/t" }));
        idp.Given(Request.Create().WithPath("/keys").UsingGet()).RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { keys = new[] { new { kty = "RSA", use = "sig", kid = jwk.Kid, n = jwk.N, e = jwk.E } } }));

        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await _factory.CreateClient().LoginAsync();
        var create = await root.PostAsJsonAsync($"{_baseUrl}/identityproviders/provider", new
        {
            type = 1,
            name = "Attack",
            enabled = true,
            oidc = new { authority = idp.Url, audience = "spa", clientId = "spa", requireHttpsMetadata = false },
            roleMappings = new[] { new { providerRole = "reader", localRoles = new[] { "AliceRole" } } }
        });
        (await IsSuccessAsync(create)).Should().BeTrue(await create.Content.ReadAsStringAsync());

        async Task<string> ListJobsAsync(params System.Security.Claims.Claim[] extra)
        {
            var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
                idp.Url, "spa", [new("sub", "mallory"), new("preferred_username", "mallory"), new("roles", "reader"), .. extra],
                DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
                new Microsoft.IdentityModel.Tokens.SigningCredentials(key, Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256)));

            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);

            return await (await SendAsync(client, "PATCH", "jobs")).Content.ReadAsStringAsync();
        }

        (await ListJobsAsync()).Should().Contain(_alphaMarker, "the mapped role applies in the Default project");
        (await ListJobsAsync(new("akid", "1"), new("akpid", _beta.ProjectId.ToString()))).Should().NotContain(_betaMarker);

        await _factory.Services.GetRequiredService<IIdentityProviderRegistry>().InvalidateAsync();
    }

    [Fact]
    public async Task ZombieAlerts_ShouldBeSplitByProject()
    {
        // Both projects have an occurrence that is stuck in the queue.
        await GetDbContext().JobOccurrences.IgnoreQueryFilters().ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Queued)
                                                                                         .SetProperty(o => o.WorkflowRunId, (Guid?)null)
                                                                                         .SetProperty(o => o.LastHeartbeat, (DateTime?)null)
                                                                                         .SetProperty(o => o.CreatedAt, DateTime.UtcNow.AddDays(-1)));

        var payloads = new System.Collections.Concurrent.ConcurrentBag<AlertPayload>();
        var detector = ActivatorUtilities.CreateInstance<ZombieOccurrenceDetectorService>(_serviceProvider,
                                                                                         Options.Create(new ZombieOccurrenceDetectorOptions { Enabled = true, CheckIntervalSeconds = 300, ZombieTimeoutMinutes = 1 }),
                                                                                         new RecordingNotifier(payloads));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await detector.StartAsync(cts.Token);

        while (payloads.Count < 2 && !cts.IsCancellationRequested)
            await Task.Delay(200, CancellationToken.None);

        await detector.StopAsync(CancellationToken.None);

        payloads.Select(p => p.ProjectId).Should().BeEquivalentTo(new int?[] { _alpha.ProjectId, _beta.ProjectId });

        var beta = JsonSerializer.Serialize(payloads.Single(p => p.ProjectId == _beta.ProjectId).AdditionalData);
        beta.Should().Contain(_beta.OccurrenceId.ToString()).And.NotContain(_alpha.OccurrenceId.ToString());
    }

    private sealed class RecordingNotifier(System.Collections.Concurrent.ConcurrentBag<AlertPayload> payloads) : IAlertNotifier
    {
        public Task<AlertResult> SendAsync(AlertType alertType, AlertPayload payload, CancellationToken cancellationToken = default)
        {
            payloads.Add(payload);

            return Task.FromResult(AlertResult.Successful());
        }

        public void SendFireAndForget(AlertType alertType, AlertPayload payload) => payloads.Add(payload);

        public bool IsAlertEnabled(AlertType alertType) => true;

        public IReadOnlyList<string> GetRoutesForAlert(AlertType alertType) => [];
    }

    [Fact]
    public async Task ProjectChannel_WithTheNameOfAGlobalOne_ShouldNotTakeOverItsMessages()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);
        var create = await bob.PostAsJsonAsync($"{_baseUrl}/notificationchannels/channel", ChannelRequest(projectId: _beta.ProjectId, name: ChannelName(_globalMarker)));
        (await IsSuccessAsync(create)).Should().BeTrue(await create.Content.ReadAsStringAsync());

        var channel = await Channels.FindAsync(ChannelName(_globalMarker), _beta.ProjectId);
        await channel.SendAsync(new NotificationMessage { Title = "T", ProjectId = _beta.ProjectId });

        _hooks.LogEntries.Should().ContainSingle().Which.RequestMessage.Path.Should().Be($"/{_globalMarker}");
    }

    private static string ChannelName(string marker) => $"{marker} channel";

    private object ChannelRequest(Guid? id = null, int? projectId = null, string name = "New channel") => new
    {
        id = id ?? Guid.Empty,
        type = 7,
        name,
        enabled = true,
        projectId,
        settings = new { webhookUrl = $"{_hooks.Url}/new" }
    };

    private async Task<Guid> SeedChannelAsync(MilvaionDbContext db, int? projectId, string marker)
    {
        _hooks.Given(Request.Create().UsingPost()).RespondWith(WireResponse.Create().WithStatusCode(200));

        var channel = new NotificationChannel
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Type = NotificationChannelType.Webhook,
            Name = ChannelName(marker),
            NormalizedName = ChannelName(marker).ToLowerInvariant(),
            Enabled = true
        };

        NotificationChannelRules.Encrypt(_factory.Services.GetRequiredService<ISecretCipher>(), channel, new NotificationChannelSettings { WebhookUrl = $"{_hooks.Url}/{marker}" });

        db.NotificationChannels.Add(channel);
        await db.SaveChangesAsync();

        return channel.Id;
    }

    /// <summary>No runtime rules, so the routes of the test apply.</summary>
    private sealed class NoRuntimeRules : ISettingsProvider
    {
        public AppSettingsDocument Current { get; } = new();

        public Task<AppSettingsDocument> GetAsync(CancellationToken cancellationToken = default) => Task.FromResult(Current);

        public Task UpdateAsync(AppSettingsDocument document, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task Writes_InBeta_LandInBeta()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var calendar = await bob.PostAsJsonAsync($"{_baseUrl}/exclusioncalendars/calendar", new { Name = "Weekends", Weekdays = new[] { 0, 6 } });
        var trigger = await bob.PostAsJsonAsync($"{_baseUrl}/jobs/job/trigger", new { JobId = _beta.JobId, Reason = "own job" });

        (await IsSuccessAsync(calendar)).Should().BeTrue(await calendar.Content.ReadAsStringAsync());
        (await IsSuccessAsync(trigger)).Should().BeTrue(await trigger.Content.ReadAsStringAsync());

        var db = GetDbContext();

        (await db.ExclusionCalendars.SingleAsync(c => c.Name == "Weekends")).ProjectId.Should().Be(_beta.ProjectId);

        var triggered = await db.JobOccurrences.Include(o => o.Logs).Where(o => o.JobId == _beta.JobId && o.Id != _beta.OccurrenceId).SingleAsync();
        triggered.ProjectId.Should().Be(_beta.ProjectId);
        triggered.Logs.Should().NotBeEmpty().And.OnlyContain(l => l.ProjectId == _beta.ProjectId);

        (await db.ActivityLogs.Where(a => a.ProjectId == _beta.ProjectId).CountAsync()).Should().BeGreaterThan(1, "activity is recorded in the project it happened in");
    }

    [Fact]
    public async Task Secret_CreatedInBeta_ResolvesOnlyForBetaJobs_AndIsNeverReturned()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);
        const string value = "beta-only-secret-value-7f3a";

        var created = await bob.PostAsJsonAsync($"{_baseUrl}/secrets/secret", new { Name = "Api-Key", Description = "test", Value = value });
        (await IsSuccessAsync(created)).Should().BeTrue(await created.Content.ReadAsStringAsync());

        var list = await bob.PatchAsJsonAsync($"{_baseUrl}/secrets", new { PageNumber = 1, RowCount = 50 });
        var listBody = await list.Content.ReadAsStringAsync();

        listBody.Should().Contain("api-key").And.Contain("{{secret:api-key}}").And.NotContain(value);

        var db = GetDbContext();
        var row = await db.Secrets.SingleAsync(s => s.Name == "api-key");

        row.ProjectId.Should().Be(_beta.ProjectId);
        row.EncryptedValue.Should().NotContain(value);

        var resolver = factory.Services.GetRequiredService<ISecretResolver>();

        (await resolver.ResolveAsync("""{"k":"{{secret:API-KEY}}"}""", _beta.ProjectId)).Should().Be($$"""{"k":"{{value}}"}""");

        var fromDefault = () => resolver.ResolveAsync("""{"k":"{{secret:api-key}}"}""", ProjectDefaults.DefaultProjectId);
        await fromDefault.Should().ThrowAsync<SecretResolutionException>("a job of another project must not see beta's secret");
    }

    [Fact]
    public async Task CalendarNames_AreUniquePerProject_NotPerInstance()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        // The Default project already has a calendar with this name.
        var response = await bob.PostAsJsonAsync($"{_baseUrl}/exclusioncalendars/calendar", new { Name = $"{_alphaMarker}-calendar", Weekdays = new[] { 0 } });

        (await IsSuccessAsync(response)).Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Workflow_InBeta_CannotReferenceAJobOfTheDefaultProject()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var response = await bob.PostAsJsonAsync($"{_baseUrl}/workflows/workflow", new
        {
            Name = "cross-project",
            Steps = new[] { new { TempId = "s1", StepName = "s1", JobId = _alpha.JobId, NodeType = 0, Order = 0 } }
        });

        (await IsSuccessAsync(response)).Should().BeFalse();
        (await GetDbContext().Workflows.AnyAsync(w => w.Name == "cross-project")).Should().BeFalse();
    }

    [Fact]
    public async Task ApiKeyCreated_InBeta_BelongsToBeta()
    {
        await CreateApiKeyInBetaAsync();

        (await GetDbContext().ApiKeys.SingleAsync(k => k.Name == "beta-key")).ProjectId.Should().Be(_beta.ProjectId);
    }

    [Fact]
    public async Task BetaApiKey_PointedAtAnotherProject_IsRejected()
    {
        var key = await CreateApiKeyInBetaAsync();
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add(MessageConstant.ApiKey, key);
        client.DefaultRequestHeaders.Add(ProjectResolution.HeaderName, ProjectDefaults.DefaultProjectSlug);

        var response = await SendAsync(client, "PATCH", "jobs");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(_alphaMarker).And.NotContain(_betaMarker);
    }

    [Fact]
    public async Task NonMember_NamingBeta_IsRejected()
    {
        var alice = await LoginInProjectAsync("alice", _betaSlug);

        var response = await SendAsync(alice, "PATCH", "jobs");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await response.Content.ReadAsStringAsync()).Should().NotContain(_betaMarker);
    }

    [Fact]
    public async Task UnknownProject_IsNotFound()
    {
        var alice = await LoginInProjectAsync("alice", "no-such-project");

        var response = await SendAsync(alice, "PATCH", "jobs");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task MemberOfBeta_HasNoProjectPermissionsInTheDefaultProject()
    {
        // bob's role is a project role: it grants nothing outside beta, and his global roles grant nothing at all.
        var bob = await _factory.CreateClient().LoginAsync("bob");

        var response = await SendAsync(bob, "PATCH", "jobs");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SuperAdmin_EntersBeta_WithoutMembership()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await LoginInProjectAsync(GlobalConstant.RootUsername, _betaSlug);

        var body = await (await SendAsync(root, "PATCH", "jobs")).Content.ReadAsStringAsync();

        body.Should().Contain(_betaMarker).And.NotContain(_alphaMarker);
    }

    #endregion

    #region Webhooks

    [Fact]
    public async Task Webhook_InBeta_TriggersInBeta_AndCannotBeManagedFromOutside()
    {
        var root = await LoginRootAsync(_betaSlug);
        var workflowId = await CreateBetaWorkflowAsync(root);

        // Another project, and a member without the permissions.
        var outside = await LoginRootAsync(ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        (await IsSuccessAsync(await outside.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", new { workflowId, name = "hook" }))).Should().BeFalse();
        (await bob.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", new { workflowId, name = "hook" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await bob.PostAsJsonAsync($"{_baseUrl}/workflows/runs/rerun", new { runId = _beta.RunId })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await bob.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/publish", new { workflowId })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        foreach (var (action, body) in new (string, object)[] { ("workflow/publish", new { workflowId }), ("workflow/restore", new { workflowId, version = 1 }), ("runs/rerun", new { runId = _beta.RunId }) })
            (await IsSuccessAsync(await outside.PostAsJsonAsync($"{_baseUrl}/workflows/{action}", body))).Should().BeFalse($"{action} is in another project");

        var (triggerId, token) = await CreateTriggerAsync(root, new { workflowId, name = "hook" });

        // Only the hash is kept, and the token is not shown again.
        var stored = await GetDbContext().WorkflowTriggers.SingleAsync(t => t.Id == triggerId);
        stored.ProjectId.Should().Be(_beta.ProjectId);
        stored.TokenHash.Should().HaveLength(64).And.NotBe(token);
        (await root.GetStringAsync($"{_baseUrl}/workflows/workflow/triggers?WorkflowId={workflowId}")).Should().Contain("hook").And.NotContain(token).And.NotContain(stored.TokenHash);

        var response = await PostHookAsync(token, """{"id": 7}""");
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        var runId = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("runId").GetGuid();
        var run = await GetDbContext().WorkflowRuns.Include(r => r.StepOccurrences).SingleAsync(r => r.Id == runId);

        run.ProjectId.Should().Be(_beta.ProjectId);
        run.Input.Should().Contain("7");
        run.StepOccurrences.Should().OnlyContain(o => o.ProjectId == _beta.ProjectId);

        // Wrong requests.
        (await PostHookAsync(token, """{"id": "private"}""")).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostHookAsync(token, "{")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PostHookAsync(token, "id=7", contentType: "application/x-www-form-urlencoded")).StatusCode.Should().Be(HttpStatusCode.UnsupportedMediaType);
        (await PostHookAsync(token, $$"""{"id": 7, "x": "{{new string('x', 300 * 1024)}}"}""")).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await PostHookAsync(token, $$"""{"id": 7, "x": "{{new string('x', 300 * 1024)}}"}""", chunked: true)).StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await PostHookAsync(new string('a', 43), "{}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // Outside its project the trigger does not exist.
        (await IsSuccessAsync(await outside.PutAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", new { triggerId, isEnabled = new { value = false, isUpdated = true } }))).Should().BeFalse();
        (await IsSuccessAsync(await outside.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers/rotate", new { triggerId }))).Should().BeFalse();
        (await IsSuccessAsync(await outside.DeleteAsync($"{_baseUrl}/workflows/workflow/triggers?TriggerId={triggerId}"))).Should().BeFalse();

        // Rotation and disabling.
        var rotated = JsonDocument.Parse(await (await root.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers/rotate", new { triggerId })).Content.ReadAsStringAsync()).RootElement.GetProperty("data").GetProperty("token").GetString();

        (await PostHookAsync(token, """{"id": 7}""")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await PostHookAsync(rotated, """{"id": 7}""")).StatusCode.Should().Be(HttpStatusCode.Accepted);

        (await IsSuccessAsync(await root.PutAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", new { triggerId, isEnabled = new { value = false, isUpdated = true } }))).Should().BeTrue();
        (await PostHookAsync(rotated, """{"id": 7}""")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Webhook_Signed_AcceptsARequestOnce()
    {
        const string secret = "hook-secret-\"quoted\"";

        var root = await LoginRootAsync(_betaSlug);
        var workflowId = await CreateBetaWorkflowAsync(root);

        (await IsSuccessAsync(await root.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", new { workflowId, name = "signed", secretName = "hook-key" }))).Should().BeFalse("the secret does not exist");
        (await IsSuccessAsync(await root.PostAsJsonAsync($"{_baseUrl}/secrets/secret", new { Name = "hook-key", Value = secret }))).Should().BeTrue();

        var (triggerId, token) = await CreateTriggerAsync(root, new { workflowId, name = "signed", secretName = "Hook-Key" });

        static string Sign(string key, long timestamp, string body)
            => "sha256=" + Convert.ToHexStringLower(System.Security.Cryptography.HMACSHA256.HashData(Encoding.UTF8.GetBytes(key), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        const string body = """{"id": 1}""";

        (await PostHookAsync(token, body)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await PostHookAsync(token, body, (now, Sign("wrong", now, body)))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await PostHookAsync(token, """{"id": 2}""", (now, Sign(secret, now, body)))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await PostHookAsync(token, body, (now - 600, Sign(secret, now - 600, body)))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Nothing was started, so the same request may be sent again: it is refused for its content, not as a replay.
        const string invalid = """{"id": "x"}""";
        (await PostHookAsync(token, invalid, (now, Sign(secret, now, invalid)))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await PostHookAsync(token, invalid, (now, Sign(secret, now, invalid)))).StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);

        (await PostHookAsync(token, body, (now, Sign(secret, now, body)))).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await PostHookAsync(token, body, (now, Sign(secret, now, body)))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await PostHookAsync(token, body, (now, Sign(secret, now, body).ToUpperInvariant().Replace("SHA256", "sha256")))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await GetDbContext().WorkflowRuns.CountAsync(r => r.WorkflowId == workflowId)).Should().Be(1);
        (await GetDbContext().WorkflowTriggers.SingleAsync(t => t.Id == triggerId)).LastTriggeredAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Webhook_ShouldWaitForTheRun_AndLimitTheRate()
    {
        var root = await LoginRootAsync(_betaSlug);
        var workflowId = await CreateBetaWorkflowAsync(root);

        var (_, limited) = await CreateTriggerAsync(root, new { workflowId, name = "limited", rateLimitPerMinute = 1, responseTimeoutSeconds = 1 });

        // The engine does not run here, so the run does not finish in time.
        (await PostHookAsync(limited, """{"id": 1}""")).StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await PostHookAsync(limited, """{"id": 1}""")).StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        var (_, waiting) = await CreateTriggerAsync(root, new { workflowId, name = "waiting", responseTimeoutSeconds = 30 });

        var request = PostHookAsync(waiting, """{"id": 42}""");

        var db = GetDbContext();
        Guid runId;

        while ((runId = await db.WorkflowRuns.Where(r => r.WorkflowId == workflowId && r.TriggerReason == "Webhook 'waiting'").Select(r => r.Id).FirstOrDefaultAsync()) == Guid.Empty)
            await Task.Delay(100);

        await db.JobOccurrences.Where(o => o.WorkflowRunId == runId).ExecuteUpdateAsync(s => s.SetProperty(o => o.StepStatus, WorkflowStepStatus.Completed).SetProperty(o => o.Result, """{"total": 3}"""));
        await db.WorkflowRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Completed));

        var response = await request;
        var answer = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        answer.GetProperty("status").GetString().Should().Be("Completed");
        answer.GetProperty("results").GetProperty("a").GetProperty("total").GetInt32().Should().Be(3);
    }

    private async Task<HttpClient> LoginRootAsync(string project)
    {
        if (!await GetDbContext().Users.AnyAsync(u => u.UserName == GlobalConstant.RootUsername))
            await SeedRootUserAndSuperAdminRoleAsync();

        return await LoginInProjectAsync(GlobalConstant.RootUsername, project);
    }

    private async Task<Guid> CreateBetaWorkflowAsync(HttpClient root)
    {
        var response = await root.PostAsJsonAsync($"{_baseUrl}/workflows/workflow", new
        {
            name = "webhook",
            inputSchema = new { type = "object", required = new[] { "id" }, properties = new { id = new { type = "integer" } } },
            steps = new[] { new { tempId = "a", key = "a", stepName = "A", nodeType = 0, jobId = _beta.JobId } }
        });

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data").GetGuid();
    }

    private async Task<(Guid Id, string Token)> CreateTriggerAsync(HttpClient root, object body)
    {
        var response = await (await root.PostAsJsonAsync($"{_baseUrl}/workflows/workflow/triggers", body)).Content.ReadAsStringAsync();
        var data = JsonDocument.Parse(response).RootElement.GetProperty("data");

        data.GetProperty("path").GetString().Should().Be($"/hooks/{data.GetProperty("token").GetString()}");

        return (data.GetProperty("id").GetGuid(), data.GetProperty("token").GetString());
    }

    private async Task<HttpResponseMessage> PostHookAsync(string token, string body, (long Timestamp, string Signature)? signed = null, string contentType = "application/json", bool chunked = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/hooks/{token}") { Content = new StringContent(body, Encoding.UTF8, contentType) };

        if (signed is { } s)
        {
            request.Headers.Add("X-Milvaion-Timestamp", s.Timestamp.ToString());
            request.Headers.Add("X-Milvaion-Signature", s.Signature);
        }

        if (chunked)
            request.Headers.TransferEncodingChunked = true;

        return await _factory.CreateClient().SendAsync(request);
    }

    #endregion

    #region Helpers

    private async Task<string> AssertNoForeignMarkerAsync(HttpClient client, IEnumerable<(string Method, string Path)> requests, string foreignMarker)
    {
        var combined = new StringBuilder();

        foreach (var (method, path) in requests)
        {
            var response = await SendAsync(client, method, path);
            var body = await response.Content.ReadAsStringAsync();

            body.Should().NotContain(foreignMarker, $"{method} {path} answered {(int)response.StatusCode} with another project's data");

            combined.Append(body);
        }

        return combined.ToString();
    }

    private async Task<HttpClient> LoginInProjectAsync(string userName, string projectSlug)
    {
        var client = await _factory.CreateClient().LoginAsync(userName);

        client.DefaultRequestHeaders.Add(ProjectResolution.HeaderName, projectSlug);

        return client;
    }

    private async Task<string> CreateApiKeyInBetaAsync()
    {
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        // Permission ids as seeded by SeedCallersAsync; a key cannot manage keys.
        var permissionIds = _readPermissions.Select((permission, index) => (permission, id: 300 + index))
                                            .Where(p => !p.permission.StartsWith(nameof(PermissionCatalog.ApiKeyManagement)))
                                            .Select(p => p.id)
                                            .ToList();

        var response = await bob.PostAsJsonAsync($"{_baseUrl}/apikeys/apiKey", new { Name = "beta-key", PermissionIdList = permissionIds });
        var body = await response.Content.ReadAsStringAsync();

        using var document = JsonDocument.Parse(body);

        var data = GetProperty(document.RootElement, "data");

        return GetProperty(data, "key").GetString() ?? throw new InvalidOperationException($"No key in {body}");
    }

    private static JsonElement GetProperty(JsonElement element, string name)
        => element.EnumerateObject().First(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static async Task<bool> IsSuccessAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
            return false;

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return GetProperty(document.RootElement, "isSuccess").GetBoolean();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), $"{_baseUrl}/{path}");

        if (method != "GET")
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");

        return client.SendAsync(request);
    }

    private async Task<string> PostMcpAsync(string apiKey, string json)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.Add(MessageConstant.ApiKey, apiKey);

        var response = await _factory.CreateClient().SendAsync(request);

        return await response.Content.ReadAsStringAsync();
    }

    /// <summary>
    /// Reads tool names and their required arguments from a tools/list answer (plain JSON or a server-sent event).
    /// </summary>
    private static List<(string Name, List<(string Name, string Type)> Required)> ParseTools(string body)
    {
        var json = body.TrimStart().StartsWith('{') ? body : string.Join('\n', body.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l[5..]));

        using var document = JsonDocument.Parse(json);

        var tools = new List<(string, List<(string, string)>)>();

        foreach (var tool in document.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray())
        {
            var schema = tool.GetProperty("inputSchema");
            var required = new List<(string, string)>();

            if (schema.TryGetProperty("required", out var requiredNames))
            {
                foreach (var requiredName in requiredNames.EnumerateArray().Select(r => r.GetString()))
                {
                    var type = schema.GetProperty("properties").GetProperty(requiredName).TryGetProperty("type", out var t) ? t.ToString() : "string";
                    required.Add((requiredName, type));
                }
            }

            tools.Add((tool.GetProperty("name").GetString(), required));
        }

        return tools;
    }

    /// <summary>
    /// Argument sets for a tool: every id of <paramref name="data"/> for an id argument, a neutral value otherwise.
    /// </summary>
    private static IEnumerable<Dictionary<string, object>> ArgumentSets(List<(string Name, string Type)> required, ProjectData data)
    {
        var idArguments = required.Where(r => r.Name.EndsWith("id", StringComparison.OrdinalIgnoreCase) || r.Name.EndsWith("ids", StringComparison.OrdinalIgnoreCase)).ToList();

        object Neutral((string Name, string Type) argument) => argument.Type switch
        {
            var t when t.Contains("integer") || t.Contains("number") => 1,
            var t when t.Contains("boolean") => false,
            var t when t.Contains("array") => Array.Empty<string>(),
            _ => argument.Name.Contains("type", StringComparison.OrdinalIgnoreCase) ? "FailureRate" : "x"
        };

        if (idArguments.Count == 0)
        {
            yield return required.ToDictionary(r => r.Name, Neutral);
            yield break;
        }

        foreach (var id in data.Ids.Append(data.ApiKeyId.ToString()))
        {
            yield return required.ToDictionary(r => r.Name, r => idArguments.Contains(r)
                ? r.Type.Contains("array") ? new[] { id } : r.Type.Contains("integer") ? int.TryParse(id, out var n) ? n : 0 : id
                : Neutral(r));
        }
    }

    private static async Task<ProjectData> SeedProjectDataAsync(MilvaionDbContext db, int projectId, string marker)
    {
        var now = DateTime.UtcNow;

        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            DisplayName = $"{marker}-job",
            Description = $"{marker}-description",
            Tags = marker,
            JobNameInWorker = $"{marker}Job",
            WorkerId = $"{marker}-worker",
            JobData = "{}",
            ExecuteAt = now.AddDays(1),
            CronExpression = "0 0 12 * * *",
            IsActive = true,
            CreationDate = now,
            CreatorUserName = GlobalConstant.SystemUsername
        };

        var occurrence = new JobOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            JobId = job.Id,
            JobName = $"{marker}Job",
            JobDisplayName = $"{marker}-job",
            CorrelationId = Guid.CreateVersion7(),
            WorkerId = $"{marker}-worker",
            Status = JobOccurrenceStatus.Failed,
            Exception = $"{marker}-exception",
            CreatedAt = now,
            StartTime = now,
            EndTime = now,
            DurationMs = 10
        };

        var log = new JobOccurrenceLog
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            OccurrenceId = occurrence.Id,
            Timestamp = now,
            Level = "Error",
            Message = $"{marker}-log",
            Category = "Leak"
        };

        var failed = new FailedOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            JobId = job.Id,
            OccurrenceId = occurrence.Id,
            CorrelationId = occurrence.CorrelationId,
            JobDisplayName = $"{marker}-job",
            JobNameInWorker = $"{marker}Job",
            WorkerId = $"{marker}-worker",
            JobData = "{}",
            Exception = $"{marker}-exception",
            FailedAt = now
        };

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Name = $"{marker}-workflow",
            Description = $"{marker}-workflow",
            Definition = new() { Steps = [new() { Id = Guid.CreateVersion7(), JobId = job.Id, StepName = $"{marker}-step" }] },
            CreationDate = now
        };

        var run = new WorkflowRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            WorkflowId = workflow.Id,
            CorrelationId = Guid.CreateVersion7(),
            Status = WorkflowStatus.Completed,
            TriggerReason = $"{marker}-run",
            Error = $"{marker}-error",
            CreatedAt = now
        };

        var report = new MetricReport
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            MetricType = "FailureRate",
            DisplayName = $"{marker}-report",
            Description = $"{marker}-report",
            Data = $$"""{"note":"{{marker}}"}""",
            PeriodStartTime = now.AddDays(-1),
            PeriodEndTime = now,
            GeneratedAt = now
        };

        var calendar = new ExclusionCalendar { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = $"{marker}-calendar", Description = $"{marker}-calendar", Weekdays = [0] };

        var secret = new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = $"{marker.ToLowerInvariant()}-secret", Description = $"{marker}-secret", EncryptedValue = "v1.AAAA", KeyId = "0000000000000000" };

        var apiKey = new MilvaionApiKey { ProjectId = projectId, Name = $"{marker}-key", Description = $"{marker}-key", MaskedKey = "mk_****", KeyVersion = 1 };

        var activity = new ActivityLog { ProjectId = projectId, UserName = $"{marker}-user", Activity = UserActivity.CreateUser, ActivityDate = DateTimeOffset.UtcNow };

        db.AddRange(job, occurrence, log, failed, workflow, run, report, calendar, secret, apiKey, activity);

        await db.SaveChangesAsync();

        return new ProjectData(projectId, job.Id, occurrence.Id, failed.Id, workflow.Id, run.Id, calendar.Id, report.Id, apiKey.Id);
    }

    /// <summary>
    /// alice: the read permissions through a global role. bob: no global permissions, a member of beta through a project role.
    /// </summary>
    private async Task SeedCallersAsync(MilvaionDbContext db, int betaId)
    {
        var permissions = _readPermissions.Select((permission, index) => new Permission
        {
            Id = 300 + index,
            Name = permission.Split('.')[1],
            NormalizedName = permission.Split('.')[1].MilvaNormalize(),
            Description = permission,
            PermissionGroup = permission.Split('.')[0],
            PermissionGroupDescription = permission
        }).ToList();

        db.Permissions.AddRange(permissions);

        var globalRole = new Role
        {
            Name = "AliceRole",
            Scope = RoleScope.Instance,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            RolePermissionRelations = [.. permissions.Select(p => new RolePermissionRelation { PermissionId = p.Id })]
        };

        var projectRole = new Role
        {
            Name = "Beta Reader",
            Scope = RoleScope.Project,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            RolePermissionRelations = [.. permissions.Select(p => new RolePermissionRelation { PermissionId = p.Id })]
        };

        db.Roles.AddRange(globalRole, projectRole);
        await db.SaveChangesAsync();

        var userManager = db.ServiceProvider.GetRequiredService<IMilvaUserManager<User, int>>();

        User NewUser(string name) => new()
        {
            UserName = name,
            NormalizedUserName = name.ToUpperInvariant(),
            Email = $"{name}@milvasoft.com",
            NormalizedEmail = $"{name}@milvasoft.com".ToUpperInvariant(),
            Name = name,
            Surname = "User",
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            EmailConfirmed = true
        };

        var alice = NewUser("alice");
        alice.RoleRelations = [new() { RoleId = globalRole.Id }];
        userManager.SetPasswordHash(alice, "defaultpass");

        var bob = NewUser("bob");
        userManager.SetPasswordHash(bob, "defaultpass");

        db.Users.AddRange(alice, bob);
        await db.SaveChangesAsync();

        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = betaId, UserId = bob.Id, RoleId = projectRole.Id, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    #endregion
}
