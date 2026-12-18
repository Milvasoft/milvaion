using FluentAssertions;
using Fulow.Application.Dtos.AccountDtos;
using Fulow.Application.Features.Account.Login;
using Fulow.Application.Features.Account.TwoFactor;
using Fulow.Application.Utils.Constants;
using Fulow.Application.Utils.PermissionManager;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.IntegrationTests.TestBase;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Fulow.IntegrationTests.ControllersTests;

[Collection(nameof(FulowTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for controllers.")]
public class TwoFactorSignInTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _userName = "ada";
    private const string _password = "defaultpass";
    private const string _account = $"{GlobalConstant.RoutePrefix}/v1.0/account";

    [Fact]
    public async Task Login_ShouldAskForACode_OnlyAfterItWasTurnedOn()
    {
        await SeedUserWithPermissionsAsync(_userName, _password);
        var client = await SignedInClientAsync();

        (await PostAsync<TwoFactorSetupDto>(client, "two-factor/setup", new SetupTwoFactorCommand { Password = "wrong" })).IsSuccess.Should().BeFalse();

        var setup = await PostAsync<TwoFactorSetupDto>(client, "two-factor/setup", new SetupTwoFactorCommand { Password = _password });

        setup.IsSuccess.Should().BeTrue();
        setup.Data.Uri.Should().Contain(setup.Data.Secret);
        (await LoginAsync()).Data.Token.Should().NotBeNull("the setup was not confirmed yet");
        (await StoredAsync()).TwoFactorSecret.Should().NotBeNullOrEmpty().And.NotContain(setup.Data.Secret);

        (await PostAsync<TwoFactorRecoveryCodesDto>(client, "two-factor/enable", new EnableTwoFactorCommand { Code = "000000" })).IsSuccess.Should().BeFalse();

        var enabled = await PostAsync<TwoFactorRecoveryCodesDto>(client, "two-factor/enable", new EnableTwoFactorCommand { Code = CodeOf(setup.Data.Secret, -1) });

        enabled.IsSuccess.Should().BeTrue();
        enabled.Data.RecoveryCodes.Should().HaveCount(10);

        var asked = await LoginAsync();

        asked.IsSuccess.Should().BeTrue();
        asked.Data.TwoFactorRequired.Should().BeTrue();
        asked.Data.Token.Should().BeNull();

        (await LoginAsync(CodeOf(setup.Data.Secret, -1))).IsSuccess.Should().BeFalse("the code was used to turn it on");

        var code = CodeOf(setup.Data.Secret);

        (await LoginAsync(code)).Data.Token.AccessToken.Should().NotBeNullOrEmpty();
        (await LoginAsync(code)).IsSuccess.Should().BeFalse("a code works once");

        (await LoginAsync(enabled.Data.RecoveryCodes[0])).Data.Token.Should().NotBeNull();
        (await LoginAsync(enabled.Data.RecoveryCodes[0])).IsSuccess.Should().BeFalse();

        var status = await (await SignedInClientAsync(enabled.Data.RecoveryCodes[1])).GetFromJsonAsync<Response<TwoFactorStatusDto>>($"{_account}/two-factor");

        status.Data.Enabled.Should().BeTrue();
        status.Data.Available.Should().BeTrue();
        status.Data.RecoveryCodesLeft.Should().Be(8);

        // Only a finished sign-in is an activity called Login.
        (await GetDbContext().ActivityLogs.CountAsync(a => a.Activity == UserActivity.Login && a.UserName == _userName)).Should().Be(5);
    }

    [Fact]
    public async Task WrongCodes_ShouldLockTheAccount_AlthoughThePasswordIsRight()
    {
        await SeedUserWithPermissionsAsync(_userName, _password);
        await GetDbContext().Users.Where(u => u.UserName == _userName).ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnabled, true));

        var codes = await TurnOnAsync(await SignedInClientAsync());

        for (var i = 0; i < 5; i++)
        {
            (await LoginAsync("000000")).IsSuccess.Should().BeFalse();
            (await LoginAsync()).IsSuccess.Should().Be(i < 4, "asking for the code must not start the count again");
        }

        (await StoredAsync()).LockoutEnd.Should().BeAfter(DateTimeOffset.UtcNow);
        (await LoginAsync(codes[0])).IsSuccess.Should().BeFalse("the account is locked");
    }

    [Fact]
    public async Task Disable_ShouldNeedThePasswordAndACode()
    {
        await SeedUserWithPermissionsAsync(_userName, _password);
        var client = await SignedInClientAsync();
        var codes = await TurnOnAsync(client);

        foreach (var (password, code) in new[] { (_password, "000000"), ("wrong", codes[0]), (_password, null) })
            (await PostAsync<object>(client, "two-factor/disable", new DisableTwoFactorCommand { Password = password, Code = code })).IsSuccess.Should().BeFalse();

        var renewed = await PostAsync<TwoFactorRecoveryCodesDto>(client, "two-factor/recovery-codes", new RenewRecoveryCodesCommand { Password = _password, Code = codes[0] });

        renewed.Data.RecoveryCodes.Should().HaveCount(10).And.NotIntersectWith(codes);
        (await PostAsync<object>(client, "two-factor/disable", new DisableTwoFactorCommand { Password = _password, Code = codes[1] })).IsSuccess.Should().BeFalse("the old codes are replaced");
        (await PostAsync<object>(client, "two-factor/disable", new DisableTwoFactorCommand { Password = _password, Code = renewed.Data.RecoveryCodes[0] })).IsSuccess.Should().BeTrue();

        (await LoginAsync()).Data.Token.Should().NotBeNull();
        (await StoredAsync()).TwoFactorSecret.Should().BeNull();
    }

    [Fact]
    public async Task Reset_ShouldNeedUserManagement_AndEndTheSessions()
    {
        await SeedUserWithPermissionsAsync(_userName, _password);
        var client = await SignedInClientAsync();
        await TurnOnAsync(client);
        var user = await StoredAsync();
        var address = $"{GlobalConstant.RoutePrefix}/v1.0/users/user/two-factor/reset";

        (await client.PostAsJsonAsync(address, new ResetTwoFactorCommand { UserId = user.Id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await SeedRootUserAndSuperAdminRoleAsync();
        var admin = await SignedInClientAsync(userName: GlobalConstant.RootUsername);
        var reset = await (await admin.PostAsJsonAsync(address, new ResetTwoFactorCommand { UserId = user.Id })).Content.ReadFromJsonAsync<Response<int>>();

        reset.IsSuccess.Should().BeTrue();
        (await GetDbContext().UserSessions.AnyAsync(s => s.UserName == _userName)).Should().BeFalse();
        (await StoredAsync()).TwoFactorEnabled.Should().BeFalse();
        (await LoginAsync()).Data.Token.Should().NotBeNull();
    }

    private static string CodeOf(string secret, int drift = 0) => TwoFactorCodes.CodeAt(secret, TwoFactorCodes.StepOf(DateTimeOffset.UtcNow) + drift);

    private async Task<List<string>> TurnOnAsync(HttpClient client)
    {
        var setup = await PostAsync<TwoFactorSetupDto>(client, "two-factor/setup", new SetupTwoFactorCommand { Password = _password });
        var enabled = await PostAsync<TwoFactorRecoveryCodesDto>(client, "two-factor/enable", new EnableTwoFactorCommand { Code = CodeOf(setup.Data.Secret) });

        return enabled.Data.RecoveryCodes;
    }

    private async Task<User> StoredAsync() => await GetDbContext().Users.AsNoTracking().SingleAsync(u => u.UserName == _userName);

    private async Task<Response<LoginResponseDto>> LoginAsync(string code = null, string userName = _userName)
        => await PostAsync<LoginResponseDto>(_factory.CreateClient(), "login", new LoginCommand { UserName = userName, Password = _password, DeviceId = "device-id", TwoFactorCode = code });

    private async Task<HttpClient> SignedInClientAsync(string code = null, string userName = _userName)
    {
        var login = await LoginAsync(code, userName);
        var client = _factory.CreateClient();

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.Data.Token.AccessToken);

        return client;
    }

    private static async Task<Response<T>> PostAsync<T>(HttpClient client, string path, object request)
        => await (await client.PostAsJsonAsync($"{_account}/{path}", request)).Content.ReadFromJsonAsync<Response<T>>();
}
