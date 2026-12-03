using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Milvaion.Application.Dtos.SettingsDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using WireMock.RequestBuilders;
using WireMock.ResponseBuilders;
using WireMock.Server;
using Xunit.Abstractions;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Providers managed through the API, signed in to with tokens of a fake OIDC provider.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for IdentityProvidersController.")]
public class IdentityProvidersControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/identityproviders";
    private const string _jobsUrl = $"{GlobalConstant.RoutePrefix}/v1.0/jobs";
    private const string _audience = "milvaion-spa";
    private const string _clientSecret = "not-a-real-client-secret";

    private readonly WireMockServer _idp = WireMockServer.Start();
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

    private string Issuer => _idp.Url;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });

        _idp.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet())
            .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new
            {
                issuer = Issuer,
                authorization_endpoint = $"{Issuer}/authorize",
                token_endpoint = $"{Issuer}/token",
                jwks_uri = $"{Issuer}/keys"
            }));

        _idp.Given(Request.Create().WithPath("/keys").UsingGet())
            .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { keys = new[] { new { kty = "RSA", use = "sig", kid = jwk.Kid, n = jwk.N, e = jwk.E } } }));

        // The host and its provider cache are shared by the collection; the rows are not.
        await _serviceProvider.GetRequiredService<IIdentityProviderRegistry>().InvalidateAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();

        await _factory.Services.GetRequiredService<IIdentityProviderRegistry>().InvalidateAsync();

        _idp.Stop();
        _idp.Dispose();
    }

    [Fact]
    public async Task SignIn_WithMappedRole_ShouldGetTheLocalRolesPermissions()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task SignIn_WithUnmappedRole_ShouldBeAuthenticatedButForbidden()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token(role: "somebody-else"))).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SignIn_WithWrongAudience_ShouldBeUnauthorized()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token(audience: "another-client"))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SignIn_WithWrongIssuer_ShouldBeUnauthorized()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token(issuer: "https://another-issuer.example.com"))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SignIn_WithAnotherKey_ShouldBeUnauthorized()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token(key: new RsaSecurityKey(RSA.Create(2048)) { KeyId = _key.KeyId }))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task SignIn_WithoutSubject_ShouldBeUnauthorized()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync(Token(subject: null))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Disable_AndDelete_ShouldApplyWithoutARestart()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.OK);

        await UpdateAsync(admin, id, enabled: false);
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.Unauthorized);

        await UpdateAsync(admin, id, enabled: true);
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.OK);

        (await admin.DeleteAsync($"{_baseUrl}/provider?providerId={id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RemovingARoleMapping_ShouldTakeThePermissionsAway()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.OK);

        await UpdateAsync(admin, id, enabled: true, withMapping: false);

        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Secrets_ShouldBeStoredEncryptedAndNeverReturned()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());

        var list = await admin.GetStringAsync(_baseUrl);
        list.Should().NotContain(_clientSecret).And.Contain(id.ToString());

        var row = await GetDbContext().IdentityProviders.AsNoTracking().SingleAsync();
        row.EncryptedSettings.Should().NotContain(_clientSecret).And.NotContain(Issuer);

        // An update without a secret keeps it.
        await UpdateAsync(admin, id, enabled: true);

        var snapshot = await _serviceProvider.GetRequiredService<IIdentityProviderRegistry>().GetAsync();
        snapshot.Providers.Single(p => p.Id == id).Oidc.ClientSecret.Should().Be(_clientSecret);
    }

    [Fact]
    public async Task PublicSettings_ShouldListEnabledProvidersWithoutSecrets()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());
        await CreateAsync(admin, Provider(name: "Second", issuer: "https://second.example.com"));
        await CreateAsync(admin, Provider(name: "Off", issuer: "https://off.example.com", enabled: false));

        var json = await _factory.CreateClient().GetStringAsync($"{GlobalConstant.RoutePrefix}/v1.0/settings/public");
        json.Should().NotContain(_clientSecret);

        var settings = await _factory.CreateClient().GetFromJsonAsync<Response<PublicSettingsDto>>($"{GlobalConstant.RoutePrefix}/v1.0/settings/public");
        settings.Data.OidcProviders.Select(p => p.Name).Should().Equal("Keycloak", "Second");
    }

    [Fact]
    public async Task SignOut_ShouldEndTheProviderSession_UnlessTheProviderSaysOtherwise()
    {
        var admin = await ArrangeAsync();

        // Left out, as by a client that does not know the setting: on.
        var first = await CreateAsync(admin, Provider());
        await CreateAsync(admin, WithEndSession(Provider(name: "Second", issuer: "https://second.example.com"), false));

        (await PublicAsync()).Should().Equal(("Keycloak", true), ("Second", false));

        var update = await (await admin.PutAsJsonAsync($"{_baseUrl}/provider", WithEndSession(Provider(id: first, secret: null), false))).Content.ReadFromJsonAsync<Response<Guid>>();
        update.IsSuccess.Should().BeTrue();

        (await PublicAsync()).Should().Equal(("Keycloak", false), ("Second", false));

        var list = await admin.GetStringAsync(_baseUrl);
        list.Should().Contain("\"endProviderSession\":false");

        async Task<List<(string, bool)>> PublicAsync()
        {
            using var json = JsonDocument.Parse(await _factory.CreateClient().GetStringAsync($"{GlobalConstant.RoutePrefix}/v1.0/settings/public"));

            return [.. json.RootElement.GetProperty("data").GetProperty("oidcProviders").EnumerateArray()
                                       .Select(p => (p.GetProperty("name").GetString(), p.TryGetProperty("endProviderSession", out var end) && end.GetBoolean()))];
        }
    }

    private static object WithEndSession(object provider, bool endProviderSession)
    {
        var node = JsonSerializer.SerializeToNode(provider)!.AsObject();
        node["oidc"]!["endProviderSession"] = endProviderSession;
        return node;
    }

    [Fact]
    public async Task Create_WithIssuerOfAnotherProvider_ShouldBeRefused()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await TryCreateAsync(admin, Provider(name: "Second"))).IsSuccess.Should().BeFalse();
        (await TryCreateAsync(admin, Provider(name: "KEYCLOAK", issuer: "https://second.example.com"))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task CreateAndUpdate_WithoutAudience_ShouldBeRefused()
    {
        var admin = await ArrangeAsync();

        (await TryCreateAsync(admin, Provider(audience: ""))).IsSuccess.Should().BeFalse();

        var id = await CreateAsync(admin, Provider());
        var update = await admin.PutAsJsonAsync($"{_baseUrl}/provider", Provider(id: id, audience: null));

        (await update.Content.ReadFromJsonAsync<Response<Guid>>()).IsSuccess.Should().BeFalse();
        (await CallJobsAsync(Token(audience: "another-client"))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Create_WithUnknownLocalRole_ShouldBeRefused()
    {
        var admin = await ArrangeAsync();

        (await TryCreateAsync(admin, Provider(localRole: "NoSuchRole"))).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Change_WithoutSuperAdmin_ShouldBeForbidden()
    {
        await SeedUserWithPermissionsAsync("ssoreader", permissions: [PermissionCatalog.IdentityProviderManagement.List, PermissionCatalog.SystemAdministration.Update, PermissionCatalog.RoleManagement.Update]);
        var client = await _factory.CreateClient().LoginAsync("ssoreader");

        (await client.GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await client.PostAsJsonAsync($"{_baseUrl}/provider", Provider())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync($"{_baseUrl}/provider", Provider())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync($"{_baseUrl}/provider?providerId={Guid.NewGuid()}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RootLogin_WithUnreadableProvider_ShouldStillWork()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        await GetDbContext().IdentityProviders.ExecuteUpdateAsync(s => s.SetProperty(p => p.EncryptedSettings, "v1.broken"));
        await _serviceProvider.GetRequiredService<IIdentityProviderRegistry>().InvalidateAsync();

        var client = await _factory.CreateClient().LoginAsync();

        (await client.GetAsync(_baseUrl)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await CallJobsAsync(Token())).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Test_OfDisabledProvider_ShouldCheckItWithoutEchoingTheAnswer()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider(enabled: false));

        var body = await TestAsync(admin, id);

        body.Should().Contain("\"Success\"").And.NotContain("authorize").And.NotContain(Issuer);
    }

    [Theory]
    [InlineData(200, "top-secret-internal-page", "InvalidMetadata")]
    [InlineData(404, "top-secret-internal-page", "Unreachable")]
    [InlineData(302, "top-secret-internal-page", "Unreachable")]
    [InlineData(200, "{\"issuer\":\"https://another-issuer.example.com\",\"jwks_uri\":\"x\",\"authorization_endpoint\":\"x\",\"token_endpoint\":\"x\"}", "IssuerMismatch")]
    public async Task Test_OfWrongAddress_ShouldReturnAFixedOutcome(int status, string answer, string outcome)
    {
        var admin = await ArrangeAsync();

        _idp.Given(Request.Create().WithPath("/other/.well-known/openid-configuration").UsingGet())
            .RespondWith(WireResponse.Create().WithStatusCode(status).WithHeader("Location", $"{Issuer}/.well-known/openid-configuration").WithBody(answer));

        var id = await CreateAsync(admin, Provider(issuer: $"{Issuer}/other", enabled: false));

        var body = await TestAsync(admin, id);

        body.Should().Contain($"\"{outcome}\"").And.NotContain("top-secret").And.NotContain("another-issuer");
    }

    [Fact]
    public async Task Test_OfUnsavedProvider_ShouldFail()
    {
        var admin = await ArrangeAsync();

        (await TestAsync(admin, Guid.NewGuid())).Should().Contain("\"isSuccess\":false");
    }

    [Fact]
    public async Task Test_WithoutSuperAdmin_ShouldBeForbidden()
    {
        await SeedUserWithPermissionsAsync("ssotester", permissions: PermissionCatalog.IdentityProviderManagement.List);
        var client = await _factory.CreateClient().LoginAsync("ssotester");

        (await client.PostAsJsonAsync($"{_baseUrl}/provider/test", new { providerId = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static async Task<string> TestAsync(HttpClient client, Guid id)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/provider/test", new { providerId = id })).Content.ReadAsStringAsync();

    [Fact]
    public async Task Hub_ShouldAcceptTokensOfAnEnabledProviderOnly()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());

        (await NegotiateAsync(Token(), inQuery: false)).Should().Be(HttpStatusCode.OK);
        (await NegotiateAsync(Token(), inQuery: true)).Should().Be(HttpStatusCode.OK);
        (await NegotiateAsync(Token(audience: "another-client"), inQuery: true)).Should().Be(HttpStatusCode.Unauthorized);

        await UpdateAsync(admin, id, enabled: false);
        (await NegotiateAsync(Token(), inQuery: true)).Should().Be(HttpStatusCode.Unauthorized);

        // Milvaion's own token.
        (await admin.PostAsync("/hubs/jobs/negotiate?negotiateVersion=1", null)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Mcp_ShouldAcceptTokensOfAnEnabledProviderOnly()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());

        (await PostToMcpAsync(Token())).Should().Be(HttpStatusCode.OK);
        (await PostToMcpAsync(Token(issuer: "https://another-issuer.example.com"))).Should().Be(HttpStatusCode.Unauthorized);

        await UpdateAsync(admin, id, enabled: false);
        (await PostToMcpAsync(Token())).Should().Be(HttpStatusCode.Unauthorized);

        (await PostToMcpAsync(admin.DefaultRequestHeaders.Authorization.Parameter)).Should().Be(HttpStatusCode.OK);
    }

    private async Task<HttpStatusCode> NegotiateAsync(string token, bool inQuery)
    {
        var client = _factory.CreateClient();

        if (!inQuery)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return (await client.PostAsync($"/hubs/jobs/negotiate?negotiateVersion=1{(inQuery ? $"&access_token={token}" : string.Empty)}", null)).StatusCode;
    }

    private async Task<HttpStatusCode> PostToMcpAsync(string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""", Encoding.UTF8, "application/json")
        };

        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return (await _factory.CreateClient().SendAsync(request)).StatusCode;
    }

    /// <summary>Seeds the root user and a local role "opsRole" that may list jobs, and signs root in.</summary>
    private async Task<HttpClient> ArrangeAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        await SeedUserWithPermissionsAsync("ops", permissions: PermissionCatalog.ScheduledJobManagement.List);

        return await _factory.CreateClient().LoginAsync();
    }

    private object Provider(string name = "Keycloak", string issuer = null, bool enabled = true, string localRole = "opsRole", Guid? id = null, string secret = _clientSecret, bool withMapping = true, string audience = _audience) => new
    {
        id = id ?? Guid.Empty,
        type = 1,
        name,
        enabled,
        oidc = new { authority = issuer ?? Issuer, audience, clientId = _audience, clientSecret = secret, requireHttpsMetadata = false },
        roleMappings = withMapping ? new[] { new { providerRole = "owner", localRoles = new[] { localRole } } } : []
    };

    private static async Task<Response<Guid>> TryCreateAsync(HttpClient client, object provider)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/provider", provider)).Content.ReadFromJsonAsync<Response<Guid>>();

    private static async Task<Guid> CreateAsync(HttpClient client, object provider)
    {
        var response = await TryCreateAsync(client, provider);

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        return response.Data;
    }

    private async Task UpdateAsync(HttpClient client, Guid id, bool enabled, bool withMapping = true)
    {
        var httpResponse = await client.PutAsJsonAsync($"{_baseUrl}/provider", Provider(id: id, enabled: enabled, secret: null, withMapping: withMapping));
        var response = await httpResponse.Content.ReadFromJsonAsync<Response<Guid>>();

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));
    }

    private string Token(string role = "owner", string audience = _audience, string issuer = null, string subject = "user-1", SecurityKey key = null)
    {
        List<Claim> claims = [new("preferred_username", "jane"), new("roles", role)];

        if (subject is not null)
            claims.Add(new Claim("sub", subject));

        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer ?? Issuer,
                                                                            audience,
                                                                            claims,
                                                                            DateTime.UtcNow.AddMinutes(-1),
                                                                            DateTime.UtcNow.AddMinutes(5),
                                                                            new SigningCredentials(key ?? _key, SecurityAlgorithms.RsaSha256)));
    }

    private async Task<HttpStatusCode> CallJobsAsync(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.PatchAsync(_jobsUrl, new StringContent("{}", Encoding.UTF8, "application/json"));

        return response.StatusCode;
    }
}
