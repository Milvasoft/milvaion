using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Connectors;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvaion.IntegrationTests.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// App integrations end to end, with every outside service answered by a stub: sign-in of connections, connector polling
/// triggers, and webhooks of Meta and Stripe.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class AppIntegrationTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : EventTriggerTestBase(factory, output)
{
    private ISecretCipher Cipher => _serviceProvider.GetRequiredService<ISecretCipher>();

    #region Connector polling

    [Fact]
    public async Task ConnectorPolling_ShouldNoteWhatIsThereThenStartARunPerNewItem()
    {
        await InitializeAsync();

        var (connection, token) = await SeedTokenConnectionAsync("gmail");
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Polling,
                                             new PollingTriggerConfig { Source = "connector", IntervalSeconds = 60, Connector = new ConnectorProbeConfig { Connection = connection, Trigger = "newMessages" } });

        var requests = new List<HttpRequestMessage>();
        var messages = """{"messages":[{"id":"m2"},{"id":"m1"}]}""";

        Http.Respond = (request, _) =>
        {
            requests.Add(request);
            return Task.FromResult(StubHttpFactory.Json(messages));
        };

        var checker = NewConnectorChecker();

        await checker.CheckAsync(trigger, Instance, CancellationToken.None);

        (await RunsOfAsync(trigger.Id)).Should().BeEmpty("the first check only notes what is there");
        (await ReloadAsync(trigger.Id)).Watermark.Should().Be(EventTriggerChecker.SeededWatermark);
        requests[0].RequestUri!.ToString().Should().StartWith("https://gmail.googleapis.com/gmail/v1/users/me/messages?").And.Contain("q=in%3Ainbox");
        requests[0].Headers.Authorization!.ToString().Should().Be($"Bearer {token}");

        messages = """{"messages":[{"id":"m4"},{"id":"m3"},{"id":"m2"},{"id":"m1"}]}""";

        await checker.CheckAsync(await ReloadAsync(trigger.Id), Instance, CancellationToken.None);

        var runs = await RunsOfAsync(trigger.Id);
        runs.Should().HaveCount(2);
        (await ReloadAsync(trigger.Id)).LastError.Should().BeNull();

        // Nothing new: nothing starts.
        await checker.CheckAsync(await ReloadAsync(trigger.Id), Instance, CancellationToken.None);
        (await RunsOfAsync(trigger.Id)).Should().HaveCount(2);
    }

    [Fact]
    public async Task ConnectorPolling_ShouldReportWhatTheServiceSaid()
    {
        await InitializeAsync();

        var (connection, _) = await SeedTokenConnectionAsync("stripe");
        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Polling,
                                             new PollingTriggerConfig { Source = "connector", IntervalSeconds = 60, Connector = new ConnectorProbeConfig { Connection = connection, Trigger = "newCharges" } });

        Http.Answer("""{"error":{"message":"Invalid API Key provided"}}""", HttpStatusCode.Unauthorized);

        await NewConnectorChecker().CheckAsync(trigger, Instance, CancellationToken.None);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("401").And.Contain("Invalid API Key provided");
    }

    [Fact]
    public async Task ConnectorPolling_OfAnUnknownConnection_ShouldFailTheCheck()
    {
        await InitializeAsync();

        var trigger = await SeedTriggerAsync(await SeedWorkflowAsync(), WorkflowTriggerKind.Polling,
                                             new PollingTriggerConfig { Source = "connector", IntervalSeconds = 60, Connector = new ConnectorProbeConfig { Connection = "nope", Trigger = "newMessages" } });

        await NewConnectorChecker().CheckAsync(trigger, Instance, CancellationToken.None);

        (await ReloadAsync(trigger.Id)).LastError.Should().Contain("no connector connection named 'nope'");
        Http.Calls.Should().Be(0);
    }

    private EventTriggerChecker NewConnectorChecker()
    {
        var store = NewStore();
        var options = Options.Create(new EventTriggerOptions());
        var secrets = _serviceProvider.GetRequiredService<EventTriggerSecrets>();

        return new EventTriggerChecker(NewFirer(store),
                                       store,
                                       new HttpPollingSource(Http, secrets, options),
                                       new JobPollingSource(ScopeFactory, Clock),
                                       _serviceProvider.GetRequiredService<ImapMailSource>(),
                                       _serviceProvider.GetRequiredService<FileSourceFactory>(),
                                       Clock,
                                       NullLogger<EventTriggerChecker>.Instance,
                                       new ConnectorPollingSource(ScopeFactory, _serviceProvider.GetRequiredService<ISecretResolver>(), Http, options));
    }

    #endregion

    #region Sign-in

    [Fact]
    public async Task SignIn_ShouldKeepTheRefreshTokenAsASecretAndGiveOutAccessTokens()
    {
        await InitializeAsync();

        var connection = await SeedSignInConnectionAsync("gmail");
        var oauth = NewOAuthService();
        var auth = BuiltInConnectors.Find("gmail")!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2)!;

        var url = new Uri(await oauth.StartAsync(connection, auth, "https://milvaion.example.com", "https://ui.example.com/settings/connectors"));
        var query = System.Web.HttpUtility.ParseQueryString(url.Query);

        url.GetLeftPart(UriPartial.Path).Should().Be("https://accounts.google.com/o/oauth2/v2/auth");
        query["client_id"].Should().Be("client-1");
        query["redirect_uri"].Should().Be("https://milvaion.example.com/api/v1/connectors/oauth/callback");
        query["code_challenge_method"].Should().Be("S256");
        query["access_type"].Should().Be("offline");
        query["scope"].Should().Contain("https://www.googleapis.com/auth/gmail.send");

        string exchange = null;

        Http.Respond = async (request, ct) =>
        {
            if (request.RequestUri!.Host == "oauth2.googleapis.com")
            {
                exchange = await request.Content!.ReadAsStringAsync(ct);
                return StubHttpFactory.Json("""{"access_token":"access-1","refresh_token":"refresh-1","expires_in":3600}""");
            }

            request.Headers.Authorization!.Parameter.Should().Be("access-1");
            return StubHttpFactory.Json("""{"email":"me@example.com"}""");
        };

        var outcome = await oauth.CompleteAsync(query["state"], "code-1", null);

        outcome!.Connected.Should().BeTrue(outcome.Message);
        outcome.RedirectUrl.Should().StartWith("https://ui.example.com/settings/connectors?oauth=connected&connection=");
        exchange.Should().Contain("grant_type=authorization_code").And.Contain("code=code-1").And.Contain("code_verifier=").And.Contain("client_secret=client-secret");

        // The state is used once.
        (await oauth.CompleteAsync(query["state"], "code-1", null)).Should().BeNull();

        var saved = await ConnectionAsync(connection.Id);
        saved.AccountName.Should().Be("me@example.com");
        saved.Secrets.Should().ContainKey("refreshToken");
        (await SecretValueAsync(connection.ProjectId, saved.Secrets["refreshToken"])).Should().Be("refresh-1");

        // The token of the sign-in is cached: no request.
        var calls = Http.Calls;
        (await oauth.GetAccessTokenAsync(saved, auth)).Should().Be("access-1");
        Http.Calls.Should().Be(calls);

        // Once it runs out, the refresh token gets a new one, and a new refresh token replaces the old.
        await _serviceProvider.GetRequiredService<IKeyValueStore>().DeleteAsync($"connector-oauth:token:{connection.Id}");
        Http.Respond = async (request, ct) =>
        {
            exchange = await request.Content!.ReadAsStringAsync(ct);
            return StubHttpFactory.Json("""{"access_token":"access-2","refresh_token":"refresh-2","expires_in":3600}""");
        };

        (await oauth.GetAccessTokenAsync(saved, auth)).Should().Be("access-2");
        exchange.Should().Contain("grant_type=refresh_token").And.Contain("refresh_token=refresh-1");
        (await SecretValueAsync(connection.ProjectId, saved.Secrets["refreshToken"])).Should().Be("refresh-2");
    }

    [Fact]
    public async Task SignIn_ThatWasTakenBack_ShouldAskToSignInAgain()
    {
        await InitializeAsync();

        var connection = await SeedSignInConnectionAsync("gmail", signedIn: true);
        var auth = BuiltInConnectors.Find("gmail")!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2)!;

        Http.Answer("""{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""", HttpStatusCode.BadRequest);

        var act = () => NewOAuthService().GetAccessTokenAsync(connection, auth);

        await act.Should().ThrowAsync<ConnectorException>().WithMessage("*no longer valid*");
        (await ConnectionAsync(connection.Id)).SignInError.Should().Contain("Token has been expired or revoked.");
    }

    [Fact]
    public async Task SignIn_ThatWasCancelled_ShouldSaySo()
    {
        await InitializeAsync();

        var connection = await SeedSignInConnectionAsync("gmail");
        var oauth = NewOAuthService();
        var auth = BuiltInConnectors.Find("gmail")!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2)!;
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(await oauth.StartAsync(connection, auth, "https://milvaion.example.com", "https://ui.example.com/c")).Query);

        var outcome = await oauth.CompleteAsync(query["state"], null, "access_denied");

        outcome!.Connected.Should().BeFalse();
        outcome.RedirectUrl.Should().Contain("oauth=failed");
        Http.Calls.Should().Be(0);
        (await ConnectionAsync(connection.Id)).Secrets.Should().BeEmpty();
    }

    [Fact]
    public async Task SignIn_WithoutAClientOnTheServer_ShouldNotStart()
    {
        await InitializeAsync();

        var connection = await SeedSignInConnectionAsync("instagram");
        var auth = BuiltInConnectors.Find("instagram")!.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2)!;

        var act = () => NewOAuthService().StartAsync(connection, auth, "https://milvaion.example.com", null);

        await act.Should().ThrowAsync<ConnectorException>().WithMessage("*no OAuth client for 'meta'*");
    }

    private ConnectorOAuthService NewOAuthService() => new(ScopeFactory,
                                                           _serviceProvider.GetRequiredService<IKeyValueStore>(),
                                                           Cipher,
                                                           Http,
                                                           Options.Create(new ConnectorOAuthOptions { Providers = new(StringComparer.OrdinalIgnoreCase) { ["google"] = new ConnectorOAuthClient { ClientId = "client-1", ClientSecret = "client-secret" } } }),
                                                           Clock,
                                                           NullLogger<ConnectorOAuthService>.Instance);

    private async Task<ConnectorConnection> SeedSignInConnectionAsync(string connector, bool signedIn = false)
    {
        var db = GetDbContext();
        var connection = new ConnectorConnection
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"conn-{Guid.NewGuid():N}",
            ConnectorKey = connector,
            Auth = "signIn",
            Settings = [],
            Secrets = [],
            IsEnabled = true
        };

        if (signedIn)
        {
            var secretName = ConnectorOAuthService.SecretNameOf(connection);
            var (encrypted, keyId) = Cipher.Encrypt("refresh-old", ISecretCipher.ContextFor(connection.ProjectId, secretName));

            db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = connection.ProjectId, Name = secretName, EncryptedValue = encrypted, KeyId = keyId });
            connection.Secrets = new() { ["refreshToken"] = secretName };
        }

        db.ConnectorConnections.Add(connection);
        await db.SaveChangesAsync();

        return connection;
    }

    private async Task<ConnectorConnection> ConnectionAsync(Guid id)
        => await GetDbContext().ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().SingleAsync(c => c.Id == id);

    private async Task<string> SecretValueAsync(int projectId, string name)
    {
        var secret = await GetDbContext().Secrets.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().SingleAsync(s => s.ProjectId == projectId && s.Name == name);

        return Cipher.Decrypt(secret.EncryptedValue, secret.KeyId, ISecretCipher.ContextFor(projectId, name));
    }

    #endregion

    #region Webhooks of services

    [Fact]
    public async Task StripeWebhook_ShouldStartOneRunPerEventItWants()
    {
        await InitializeAsync();

        var (workflow, token) = await SeedPresetWebhookAsync(new WebhookPresetConfig { Preset = WebhookPresets.Stripe, Events = ["invoice.*"] }, "whsec_test");
        var client = _factory.CreateClient();

        async Task<HttpResponseMessage> SendAsync(string body, string secret = "whsec_test")
        {
            var t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/hooks/{token}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            request.Headers.Add("Stripe-Signature", $"t={t},v1={Hex(secret, $"{t}.{body}")}");

            return await client.SendAsync(request);
        }

        var paid = """{"id":"evt_1","type":"invoice.paid","data":{"object":{"id":"in_1"}}}""";

        (await SendAsync(paid)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync(paid)).StatusCode.Should().Be(HttpStatusCode.OK, "Stripe sends an event again until it gets a 200");
        (await SendAsync("""{"id":"evt_2","type":"customer.created","data":{"object":{}}}""")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendAsync("""{"id":"evt_3","type":"invoice.paid"}""", "whsec_other")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var runs = await GetDbContext().WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(r => r.WorkflowId == workflow.Id).ToListAsync();
        runs.Should().ContainSingle();
    }

    [Fact]
    public async Task MetaWebhook_ShouldAnswerTheVerificationAndSplitChanges()
    {
        await InitializeAsync();

        var (workflow, token) = await SeedPresetWebhookAsync(new WebhookPresetConfig { Preset = WebhookPresets.Meta, VerifyTokenSecret = "meta-verify" }, "app-secret", ("meta-verify", "my-verify-token"));
        var client = _factory.CreateClient();

        var verified = await client.GetAsync($"/hooks/{token}?hub.mode=subscribe&hub.verify_token=my-verify-token&hub.challenge=12345");
        verified.StatusCode.Should().Be(HttpStatusCode.OK);
        (await verified.Content.ReadAsStringAsync()).Should().Be("12345");

        (await client.GetAsync($"/hooks/{token}?hub.mode=subscribe&hub.verify_token=wrong&hub.challenge=12345")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        const string body = """{"object":"instagram","entry":[{"id":"1","time":5,"changes":[{"field":"comments","value":{"id":"c1"}},{"field":"comments","value":{"id":"c2"}}]}]}""";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/hooks/{token}") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Hub-Signature-256", $"sha256={Hex("app-secret", body)}");

        var response = await client.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var runs = await GetDbContext().WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(r => r.WorkflowId == workflow.Id).ToListAsync();
        runs.Should().HaveCount(2);
    }

    private static string Hex(string secret, string text) => Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(text)));

    private async Task<(Workflow Workflow, string Token)> SeedPresetWebhookAsync(WebhookPresetConfig preset, string signingSecret, params (string Name, string Value)[] more)
    {
        var workflow = await SeedWorkflowAsync();
        var db = GetDbContext();
        var signingName = $"sign-{Guid.NewGuid():N}"[..20];

        foreach (var (name, value) in more.Prepend((signingName, signingSecret)))
        {
            if (await db.Secrets.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AnyAsync(s => s.ProjectId == workflow.ProjectId && s.Name == name))
                continue;

            var (encrypted, keyId) = Cipher.Encrypt(value, ISecretCipher.ContextFor(workflow.ProjectId, name));
            db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = workflow.ProjectId, Name = name, EncryptedValue = encrypted, KeyId = keyId });
        }

        var token = WorkflowTriggerToken.Create();

        db.WorkflowTriggers.Add(new WorkflowTrigger
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            Name = preset.Preset,
            Kind = WorkflowTriggerKind.Webhook,
            IsEnabled = true,
            TokenHash = WorkflowTriggerToken.Hash(token),
            SecretName = signingName,
            Config = preset.ToJson(),
            RateLimitPerMinute = 60,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = "test",
        });

        await db.SaveChangesAsync();

        return (workflow, token);
    }

    #endregion

    private async Task<(string Name, string Token)> SeedTokenConnectionAsync(string connector)
    {
        var db = GetDbContext();
        var name = $"conn-{Guid.NewGuid():N}";
        var token = $"token-{Guid.NewGuid():N}";
        var secretName = $"{name}-key";
        var (encrypted, keyId) = Cipher.Encrypt(token, ISecretCipher.ContextFor(ProjectDefaults.DefaultProjectId, secretName));

        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = ProjectDefaults.DefaultProjectId, Name = secretName, EncryptedValue = encrypted, KeyId = keyId });
        db.ConnectorConnections.Add(new ConnectorConnection
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = name,
            ConnectorKey = connector,
            Auth = "token",
            Settings = [],
            Secrets = new() { ["token"] = secretName },
            IsEnabled = true
        });

        await db.SaveChangesAsync();

        return (name, token);
    }
}
