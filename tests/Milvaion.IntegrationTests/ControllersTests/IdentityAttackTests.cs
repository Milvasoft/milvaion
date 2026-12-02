using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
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
using WireMock.Server;
using Xunit.Abstractions;
using WireResponse = WireMock.ResponseBuilders.Response;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// What a user, or the operator, of one identity provider must not be able to do. Two fake providers, one trusted less.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Attacks on external sign-in.")]
public class IdentityAttackTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _root = $"{GlobalConstant.RoutePrefix}/v1.0";
    private const string _audience = "milvaion-spa";

    private readonly FakeProvider _company = new();
    private readonly FakeProvider _partner = new();

    private IIdentityProviderRegistry Registry => _factory.Services.GetRequiredService<IIdentityProviderRegistry>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Registry.InvalidateAsync();
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Registry.InvalidateAsync();

        _company.Dispose();
        _partner.Dispose();
    }

    [Fact]
    public async Task UserNameInTheToken_ShouldNotImpersonateAnotherAccount()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);

        (await GetAsync(_company.Token("user-1", "jane"), "account/detail")).Should().Contain("jane");

        // Taken by the root user, so the account keeps its name. The request must not run under the claimed one.
        var body = await GetAsync(_company.Token("user-1", GlobalConstant.RootUsername), "account/detail");

        body.Should().Contain("\"userName\":\"jane\"").And.NotContain($"\"userName\":\"{GlobalConstant.RootUsername}\"");
    }

    [Fact]
    public async Task GroupOfAnotherProvider_ShouldNotInheritAMirroredRole()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);
        await CreateAsync(admin, "Partner", _partner);

        // The company's group is mirrored and an administrator gives it permissions.
        (await CallJobsAsync(_company.Token("user-1", "jane", "admins"))).Should().Be(HttpStatusCode.Forbidden);

        var db = GetDbContext();
        var role = await db.Roles.SingleAsync(r => r.Name == "admins");
        var permission = await db.Permissions.SingleAsync(p => p.PermissionGroup == nameof(PermissionCatalog.ScheduledJobManagement));
        db.RolePermissionRelations.Add(new RolePermissionRelation { RoleId = role.Id, PermissionId = permission.Id });
        await db.SaveChangesAsync();
        await InvalidateClaimsAsync();

        (await CallJobsAsync(_company.Token("user-1", "jane", "admins"))).Should().Be(HttpStatusCode.OK);
        (await CallJobsAsync(_partner.Token("user-1", "mallory", "admins"))).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SuperAdminInTheToken_ShouldGrantNothing()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);

        var token = _company.Token("user-1", "jane", nameof(PermissionCatalog.App.SuperAdmin),
                                   new Claim(ClaimTypes.Role, PermissionCatalog.App.SuperAdmin),
                                   new Claim("role", PermissionCatalog.App.SuperAdmin),
                                   new Claim("roles", PermissionCatalog.App.SuperAdmin),
                                   new Claim(MilvaionClaimTypes.UserId, "1"));

        (await CallJobsAsync(token)).Should().Be(HttpStatusCode.Forbidden);
        (await GetStatusAsync(token, "identityproviders")).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task SameSubjectAtTwoProviders_ShouldBeTwoAccounts()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);
        await CreateAsync(admin, "Partner", _partner);

        (await GetAsync(_company.Token("user-1", "jane"), "account/detail")).Should().Contain("jane");
        (await GetAsync(_partner.Token("user-1", "mallory"), "account/detail")).Should().Contain("mallory").And.NotContain("jane");

        (await GetDbContext().Users.CountAsync(u => u.ExternalSubject == "user-1")).Should().Be(2);
    }

    [Fact]
    public async Task TokenNamingAnotherProvidersIssuer_ShouldBeRejected()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);
        await CreateAsync(admin, "Partner", _partner);

        (await CallJobsAsync(_partner.Token("user-1", "jane", "owner", issuer: _company.Issuer))).Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task IssuerAndSubject_ShouldNotCollideInTheClaimsCache()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IExternalIdentityService>();
        var tag = Guid.NewGuid().ToString("N");

        var victim = await service.GetOrBuildClaimsAsync(new ExternalIdentityDescriptor { Provider = ExternalProvider.Oidc, Issuer = $"https://{tag}:8443", Subject = "alice", UserName = "alice" });
        var attacker = await service.GetOrBuildClaimsAsync(new ExternalIdentityDescriptor { Provider = ExternalProvider.Oidc, Issuer = $"https://{tag}", Subject = "8443:alice", UserName = "mallory" });

        attacker.Single(c => c.Type == MilvaionClaimTypes.UserId).Value.Should().NotBe(victim.Single(c => c.Type == MilvaionClaimTypes.UserId).Value);
    }

    [Fact]
    public async Task GroupNameWithAComma_ShouldNotServeTheClaimsOfTwoGroups()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IExternalIdentityService>();
        await SeedUserWithPermissionsAsync("ops", permissions: PermissionCatalog.ScheduledJobManagement.List);

        ExternalIdentityDescriptor Descriptor(string[] mirrored, string[] local) => new() { Provider = ExternalProvider.Oidc, Issuer = "https://comma.example.com", Subject = "s", UserName = "comma", RoleNames = mirrored, LocalRoleNames = local };

        (await service.GetOrBuildClaimsAsync(Descriptor(["a"], ["opsRole"]))).Should().Contain(c => c.Type == ClaimTypes.Role);
        (await service.GetOrBuildClaimsAsync(Descriptor(["a,opsRole"], []))).Should().NotContain(c => c.Type == ClaimTypes.Role);
        (await service.GetOrBuildClaimsAsync(Descriptor(["a", "opsRole"], []))).Should().NotContain(c => c.Type == ClaimTypes.Role, "a group named like a local role grants nothing");
    }

    [Fact]
    public async Task OidcIdentity_ShouldNotTakeOverADirectoryAccount()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<IExternalIdentityService>();

        var directory = await service.ResolveAndBuildClaimsAsync(new ExternalIdentityDescriptor { Provider = ExternalProvider.Ldap, Issuer = "ldap.example.com", Subject = "cn=jane", UserName = "jane" });
        var directoryId = directory.Single(c => c.Type == MilvaionClaimTypes.UserId).Value;

        var takeOver = async () => await service.ResolveAndBuildClaimsAsync(new ExternalIdentityDescriptor { Provider = ExternalProvider.Oidc, Issuer = "ldap.example.com", Subject = "cn=jane", UserName = "mallory" });

        try
        {
            (await takeOver()).Single(c => c.Type == MilvaionClaimTypes.UserId).Value.Should().NotBe(directoryId);
        }
        catch (Exception ex) when (ex is DbUpdateException)
        {
            // Refused by the unique index: also fine.
        }
    }

    [Fact]
    public async Task DisabledProvider_ShouldCloseTheConnectionsOfItsUsersOnly()
    {
        var admin = await ArrangeAsync();
        var companyId = await CreateAsync(admin, "Company", _company);
        await CreateAsync(admin, "Partner", _partner);

        using var jane = await HubSocket.OpenAsync(_factory, _company.Token("user-1", "jane"));
        using var other = await HubSocket.OpenAsync(_factory, _partner.Token("user-2", "other"));
        using var root = await HubSocket.OpenAsync(_factory, admin.DefaultRequestHeaders.Authorization.Parameter);

        (await jane.IsConnectedAsync()).Should().BeTrue();
        (await other.IsConnectedAsync()).Should().BeTrue();
        (await root.IsConnectedAsync()).Should().BeTrue();
        (await jane.IsClosedWithinAsync(TimeSpan.FromSeconds(7))).Should().BeFalse("the provider is enabled");

        var update = await admin.PutAsJsonAsync($"{_root}/identityproviders/provider", Provider("Company", _company, companyId, enabled: false));
        (await update.Content.ReadFromJsonAsync<Response<Guid>>()).IsSuccess.Should().BeTrue();

        (await jane.IsClosedWithinAsync(TimeSpan.FromSeconds(20))).Should().BeTrue();
        (await other.IsClosedWithinAsync(TimeSpan.FromSeconds(7))).Should().BeFalse();
        (await root.IsClosedWithinAsync(TimeSpan.Zero)).Should().BeFalse();
    }

    [Fact]
    public async Task LockedUser_ShouldBeRefusedUntilUnlocked()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);
        var token = _company.Token("user-1", "jane");

        using var socket = await HubSocket.OpenAsync(_factory, token);
        (await socket.IsConnectedAsync()).Should().BeTrue();
        (await GetStatusAsync(token, "account/detail")).Should().Be(HttpStatusCode.OK);

        var user = await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == "jane");
        await SetLockAsync(admin, user.Id, true);

        (await GetStatusAsync(token, "account/detail")).Should().Be(HttpStatusCode.Unauthorized, "the cached claims must not outlive the lock");
        (await socket.IsClosedWithinAsync(TimeSpan.FromSeconds(20))).Should().BeTrue();
        (await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.Id == user.Id)).LockoutEnd.Should().BeAfter(DateTimeOffset.UtcNow.AddYears(50));
        (await admin.GetStringAsync($"{_root}/users/user?UserId={user.Id}")).Should().Contain("\"isLocked\":true");

        await SetLockAsync(admin, user.Id, false);
        (await GetStatusAsync(token, "account/detail")).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DeletedUser_ShouldComeBackWithTheNextToken()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, "Company", _company);
        var token = _company.Token("user-1", "jane");
        (await GetStatusAsync(token, "account/detail")).Should().Be(HttpStatusCode.OK);

        var user = await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == "jane");
        (await admin.DeleteAsync($"{_root}/users/user?UserId={user.Id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        await InvalidateClaimsAsync();

        // Documented: deleting does not block.
        (await GetStatusAsync(token, "account/detail")).Should().Be(HttpStatusCode.OK);
        (await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == "jane" && !u.IsDeleted)).Id.Should().NotBe(user.Id);
    }

    private static async Task SetLockAsync(HttpClient admin, int userId, bool locked)
    {
        var httpResponse = await admin.PutAsJsonAsync($"{_root}/users/user", new { id = userId, lockout = new { value = locked, isUpdated = true } });

        (await httpResponse.Content.ReadFromJsonAsync<Response<int>>()).IsSuccess.Should().BeTrue();
    }

    private async Task<HttpClient> ArrangeAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        await SeedUserWithPermissionsAsync("ops", permissions: PermissionCatalog.ScheduledJobManagement.List);

        return await _factory.CreateClient().LoginAsync();
    }

    private static async Task<Guid> CreateAsync(HttpClient admin, string name, FakeProvider provider)
    {
        var httpResponse = await admin.PostAsJsonAsync($"{_root}/identityproviders/provider", Provider(name, provider));

        var response = await httpResponse.Content.ReadFromJsonAsync<Response<Guid>>();

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        return response.Data;
    }

    private static object Provider(string name, FakeProvider provider, Guid id = default, bool enabled = true) => new
    {
        id,
        type = 1,
        name,
        enabled,
        oidc = new { authority = provider.Issuer, audience = _audience, clientId = _audience, requireHttpsMetadata = false },
        roleMappings = Array.Empty<object>()
    };

    private async Task InvalidateClaimsAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IExternalIdentityService>().InvalidateAllAsync();
    }

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private async Task<string> GetAsync(string token, string path) => await (await Client(token).GetAsync($"{_root}/{path}")).Content.ReadAsStringAsync();

    private async Task<HttpStatusCode> GetStatusAsync(string token, string path) => (await Client(token).GetAsync($"{_root}/{path}")).StatusCode;

    private async Task<HttpStatusCode> CallJobsAsync(string token)
        => (await Client(token).PatchAsync($"{_root}/jobs", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode;

    private sealed class FakeProvider : IDisposable
    {
        private readonly WireMockServer _server = WireMockServer.Start();
        private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = Guid.NewGuid().ToString("N") };

        public FakeProvider()
        {
            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(new RsaSecurityKey(_key.Rsa.ExportParameters(false)) { KeyId = _key.KeyId });

            _server.Given(Request.Create().WithPath("/.well-known/openid-configuration").UsingGet())
                   .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { issuer = Issuer, authorization_endpoint = $"{Issuer}/a", token_endpoint = $"{Issuer}/t", jwks_uri = $"{Issuer}/keys" }));

            _server.Given(Request.Create().WithPath("/keys").UsingGet())
                   .RespondWith(WireResponse.Create().WithStatusCode(200).WithBodyAsJson(new { keys = new[] { new { kty = "RSA", use = "sig", kid = jwk.Kid, n = jwk.N, e = jwk.E } } }));
        }

        public string Issuer => _server.Url;

        public string Token(string subject, string userName, string role = "nobody", params Claim[] extra) => Token(subject, userName, role, Issuer, extra);

        public string Token(string subject, string userName, string role, string issuer, params Claim[] extra)
            => new JwtSecurityTokenHandler { OutboundClaimTypeMap = new Dictionary<string, string>() }.WriteToken(new JwtSecurityToken(issuer,
                                                                                                                                      _audience,
                                                                                                                                      [new("sub", subject), new("preferred_username", userName), new("roles", role), .. extra],
                                                                                                                                      DateTime.UtcNow.AddMinutes(-1),
                                                                                                                                      DateTime.UtcNow.AddMinutes(5),
                                                                                                                                      new SigningCredentials(_key, SecurityAlgorithms.RsaSha256)));

        public void Dispose()
        {
            _server.Stop();
            _server.Dispose();
        }
    }
}
