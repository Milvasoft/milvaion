using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.AccountDtos;
using Milvaion.Application.Features.Account.Login;
using Milvaion.Application.Features.Account.RefreshLogin;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Directory sign-in against a real OpenLDAP server, with the provider managed through the API.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for directory sign-in.")]
public class LdapSignInTests(CustomWebApplicationFactory factory, OpenLdapFixture ldap, ITestOutputHelper output) : IntegrationTestBase(factory, output), IClassFixture<OpenLdapFixture>
{
    private const string _root = $"{GlobalConstant.RoutePrefix}/v1.0";
    private const string _deviceId = "ldap-device";

    private IIdentityProviderRegistry Registry => _factory.Services.GetRequiredService<IIdentityProviderRegistry>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await Registry.InvalidateAsync();
        await ldap.SetOperatorAsync("jane");
    }

    public override async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await Registry.InvalidateAsync();
    }

    [Fact]
    public async Task Login_WithTheDirectoryPassword_ShouldProvisionTheUserWithTheMappedRole()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        var login = await LoginAsync("jane");

        login.IsSuccess.Should().BeTrue();
        (await CallJobsAsync(login.Data.Token.AccessToken)).Should().Be(HttpStatusCode.OK);

        var user = await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == "jane");
        user.Provider.Should().Be(ExternalProvider.Ldap);
        user.Issuer.Should().Be(ldap.Host);
        user.Email.Should().Be("jane@example.org");
        user.PasswordHash.Should().BeNull();
    }

    [Theory]
    [InlineData("jane", "wrong-password")]
    [InlineData("jane", " ")]
    [InlineData("nobody", OpenLdapFixture.UserPassword)]
    [InlineData("jane)(cn=*", OpenLdapFixture.UserPassword)]
    [InlineData("jane,ou=users", OpenLdapFixture.UserPassword)]
    public async Task Login_WithWrongCredentials_ShouldBeRefused(string userName, string password)
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await LoginAsync(userName, password)).IsSuccess.Should().BeFalse();
        (await GetDbContext().Users.AsNoTracking().AnyAsync(u => u.Provider == ExternalProvider.Ldap)).Should().BeFalse();
    }

    [Fact]
    public async Task Login_OfUserWithoutTheGroup_ShouldGrantNothing()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await CallJobsAsync((await LoginAsync("joe")).Data.Token.AccessToken)).Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Login_AfterLeavingTheGroup_ShouldTakeTheRoleAway()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());
        (await CallJobsAsync((await LoginAsync("jane")).Data.Token.AccessToken)).Should().Be(HttpStatusCode.OK);

        await ldap.SetOperatorAsync("joe");
        (await CallJobsAsync((await LoginAsync("jane")).Data.Token.AccessToken)).Should().Be(HttpStatusCode.Forbidden);

        await ldap.SetOperatorAsync("jane");
        (await CallJobsAsync((await LoginAsync("jane")).Data.Token.AccessToken)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Refresh_ShouldWorkUntilTheDirectoryIsDisabled()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());

        var first = await LoginAsync("jane");
        var second = await RefreshAsync(first);
        second.IsSuccess.Should().BeTrue();

        (await UpdateAsync(admin, Provider(id: id, enabled: false, password: null))).IsSuccess.Should().BeTrue();

        (await RefreshAsync(second)).IsSuccess.Should().BeFalse();
        (await LoginAsync("jane")).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task DisabledDirectory_ShouldCloseConnectionsAndRefuseNewOnes()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());
        var token = (await LoginAsync("jane")).Data.Token.AccessToken;

        using var open = await HubSocket.OpenAsync(_factory, token);
        (await open.IsConnectedAsync()).Should().BeTrue();

        (await UpdateAsync(admin, Provider(id: id, enabled: false, password: null))).IsSuccess.Should().BeTrue();
        (await open.IsClosedWithinAsync(TimeSpan.FromSeconds(20))).Should().BeTrue();

        // The token is still valid, so the hub has to refuse it itself.
        using var again = await HubSocket.OpenAsync(_factory, token);
        (await again.IsConnectedAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task LockedUser_ShouldNotSignInOrRenewUntilUnlocked()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());
        var login = await LoginAsync("jane");
        var user = await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == "jane");

        await SetLockAsync(admin, user.Id, true);
        (await LoginAsync("jane")).IsSuccess.Should().BeFalse();
        (await RefreshAsync(login)).IsSuccess.Should().BeFalse();

        await SetLockAsync(admin, user.Id, false);
        (await LoginAsync("jane")).IsSuccess.Should().BeTrue();
    }

    private static async Task SetLockAsync(HttpClient admin, int userId, bool locked)
    {
        var httpResponse = await admin.PutAsJsonAsync($"{_root}/users/user", new { id = userId, lockout = new { value = locked, isUpdated = true } });

        (await httpResponse.Content.ReadFromJsonAsync<Response<int>>()).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task RootLogin_WithTheDirectoryEnabled_ShouldStayLocal()
    {
        var admin = await ArrangeAsync();
        await CreateAsync(admin, Provider());

        (await LoginAsync(GlobalConstant.RootUsername, "defaultpass")).IsSuccess.Should().BeTrue();
        (await LoginAsync(GlobalConstant.RootUsername, OpenLdapFixture.UserPassword)).IsSuccess.Should().BeFalse();
    }

    [Fact]
    public async Task Update_WithAnotherServerAndNoPassword_ShouldBeRefused()
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider());

        (await UpdateAsync(admin, Provider(id: id, password: null, port: ldap.Port == 1389 ? 1390 : 1389))).IsSuccess.Should().BeFalse();
        (await UpdateAsync(admin, Provider(id: id, password: null))).IsSuccess.Should().BeTrue();
    }

    [Theory]
    [InlineData(OpenLdapFixture.ServiceDn, OpenLdapFixture.ServicePassword, OpenLdapFixture.BaseDn, "Success")]
    [InlineData(OpenLdapFixture.ServiceDn, "wrong-password", OpenLdapFixture.BaseDn, "BindRefused")]
    [InlineData(OpenLdapFixture.ServiceDn, OpenLdapFixture.ServicePassword, "dc=missing,dc=org", "SearchBaseUnavailable")]
    [InlineData(null, null, OpenLdapFixture.BaseDn, "ReachableOnly")]
    public async Task Test_ShouldReportTheOutcome(string bindDn, string password, string baseDn, string outcome)
    {
        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider(bindDn: bindDn, password: password, baseDn: baseDn, enabled: false));

        (await TestAsync(admin, id)).Should().Contain($"\"outcome\":\"{outcome}\"");
    }

    [Fact]
    public async Task Test_OfClosedPort_ShouldBeUnreachable()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var admin = await ArrangeAsync();
        var id = await CreateAsync(admin, Provider(port: closedPort, enabled: false));

        (await TestAsync(admin, id)).Should().Contain("\"outcome\":\"Unreachable\"");
    }

    /// <summary>Seeds the root user and a local role "opsRole" that may list jobs, and signs root in.</summary>
    private async Task<HttpClient> ArrangeAsync()
    {
        await SeedRootUserAndSuperAdminRoleAsync();
        await SeedUserWithPermissionsAsync("ops", permissions: PermissionCatalog.ScheduledJobManagement.List);

        return await _factory.CreateClient().LoginAsync();
    }

    private object Provider(Guid? id = null, bool enabled = true, string bindDn = OpenLdapFixture.ServiceDn, string password = OpenLdapFixture.ServicePassword, string baseDn = OpenLdapFixture.BaseDn, int? port = null) => new
    {
        id = id ?? Guid.Empty,
        type = 2,
        name = "Directory",
        enabled,
        ldap = new
        {
            host = ldap.Host,
            port = port ?? ldap.Port,
            useSsl = false,
            baseDn,
            bindDn,
            bindPassword = password,
            userDnFormat = $"cn={{0}},ou=users,{OpenLdapFixture.BaseDn}",
            userSearchFilter = "(cn={0})"
        },
        roleMappings = new[] { new { providerRole = "Operators", localRoles = new[] { "opsRole" } } }
    };

    private static async Task<Guid> CreateAsync(HttpClient admin, object provider)
    {
        var httpResponse = await admin.PostAsJsonAsync($"{_root}/identityproviders/provider", provider);
        var response = await httpResponse.Content.ReadFromJsonAsync<Response<Guid>>();

        response.IsSuccess.Should().BeTrue(string.Join(' ', response.Messages?.Select(m => m.Message) ?? []));

        return response.Data;
    }

    private static async Task<Response<Guid>> UpdateAsync(HttpClient admin, object provider)
        => await (await admin.PutAsJsonAsync($"{_root}/identityproviders/provider", provider)).Content.ReadFromJsonAsync<Response<Guid>>();

    private static async Task<string> TestAsync(HttpClient admin, Guid id)
        => await (await admin.PostAsJsonAsync($"{_root}/identityproviders/provider/test", new { providerId = id })).Content.ReadAsStringAsync();

    private async Task<Response<LoginResponseDto>> LoginAsync(string userName, string password = OpenLdapFixture.UserPassword)
    {
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{_root}/account/login", new LoginCommand { UserName = userName, Password = password, DeviceId = _deviceId });

        return await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
    }

    private async Task<Response<LoginResponseDto>> RefreshAsync(Response<LoginResponseDto> login)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Data.Token.AccessToken);

        var httpResponse = await client.PostAsJsonAsync($"{_root}/account/login/refresh", new RefreshLoginCommand { UserName = "jane", DeviceId = _deviceId, RefreshToken = login.Data.Token.RefreshToken });

        return await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
    }

    private async Task<HttpStatusCode> CallJobsAsync(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return (await client.PatchAsync($"{_root}/jobs", new StringContent("{}", Encoding.UTF8, "application/json"))).StatusCode;
    }
}
