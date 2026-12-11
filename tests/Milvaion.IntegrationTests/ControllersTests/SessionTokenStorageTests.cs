using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Api.Migrations;
using Milvaion.Application.Dtos.AccountDtos;
using Milvaion.Application.Features.Account.Login;
using Milvaion.Application.Features.Account.Logout;
using Milvaion.Application.Features.Account.RefreshLogin;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Session tokens are stored as SHA-256 hashes, archived sessions keep no tokens, and the migrations convert existing rows.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Session tokens are not stored in plain text.")]
public class SessionTokenStorageTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _accountUrl = $"{GlobalConstant.RoutePrefix}/v1.0/account";
    private const string _deviceId = "session-device";

    [Fact]
    public async Task Login_ShouldStoreOnlyHashesOfTheTokens_AndRefreshAndLogoutShouldStillWork()
    {
        // Arrange
        await SeedRootUserAndSuperAdminRoleAsync();

        // Act
        var token = await LoginAsync();

        // Assert
        var session = await ReadSessionAsync();
        session.AccessToken.Should().NotBe(token.AccessToken).And.Be(UserSession.HashToken(token.AccessToken));
        session.RefreshToken.Should().NotBe(token.RefreshToken).And.Be(UserSession.HashToken(token.RefreshToken));

        var refreshed = await RefreshAsync(token);
        refreshed.IsSuccess.Should().BeTrue();

        var newSession = await ReadSessionAsync();
        newSession.RefreshToken.Should().Be(UserSession.HashToken(refreshed.Data.Token.RefreshToken));

        var replayed = await RefreshAsync(token);
        replayed.IsSuccess.Should().BeFalse("the old refresh token belongs to the replaced session");

        var logout = await LogoutAsync(refreshed.Data.Token.AccessToken);
        logout.IsSuccess.Should().BeTrue();

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();
        (await dbContext.UserSessions.AsNoTracking().CountAsync()).Should().Be(0);

        var archived = await dbContext.UserSessionHistories.AsNoTracking().ToListAsync();
        archived.Should().NotBeEmpty();
        archived.Should().OnlyContain(h => h.AccessToken == null && h.RefreshToken == null);
    }

    [Fact]
    public async Task Migrations_ShouldClearArchivedTokensAndHashActiveOnes_KeepingUsersSignedIn()
    {
        // Arrange: the database as 1.6.9 left it, with plain tokens in both tables.
        await SeedRootUserAndSuperAdminRoleAsync();

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();
        var migrator = dbContext.GetService<IMigrator>();
        var migrations = dbContext.Database.GetMigrations().ToList();
        var beforeFix = migrations[migrations.IndexOf(ClearSessionHistoryTokens.MigrationId) - 1];

        await migrator.MigrateAsync(beforeFix);

        try
        {
            var token = await LoginAsync();

            await dbContext.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE "UserSessions" SET "AccessToken" = {token.AccessToken}, "RefreshToken" = {token.RefreshToken}
                """);

            // Only the columns that exist at this old schema: a full User row would read columns later migrations add.
            var root = await dbContext.Users.AsNoTracking().Where(u => u.UserName == "rootuser").Select(u => new { u.Id, u.UserName }).SingleAsync();

            dbContext.UserSessionHistories.Add(new UserSessionHistory
            {
                UserId = root.Id,
                UserName = root.UserName,
                DeviceId = "old-device",
                ExpiryDate = DateTime.UtcNow,
                AccessToken = "old-plain-access-token",
                RefreshToken = "old-plain-refresh-token",
            });

            await dbContext.SaveChangesAsync();

            // Act
            await migrator.MigrateAsync();

            // Assert
            var archived = await dbContext.UserSessionHistories.AsNoTracking().ToListAsync();
            archived.Should().ContainSingle(h => h.DeviceId == "old-device");
            archived.Should().OnlyContain(h => h.AccessToken == null && h.RefreshToken == null);

            var session = await ReadSessionAsync();
            session.AccessToken.Should().Be(UserSession.HashToken(token.AccessToken));
            session.RefreshToken.Should().Be(UserSession.HashToken(token.RefreshToken));

            var refreshed = await RefreshAsync(token);
            refreshed.IsSuccess.Should().BeTrue("a session hashed in place keeps working with the tokens the client holds");
        }
        finally
        {
            await migrator.MigrateAsync();
        }
    }

    private async Task<Milvasoft.Identity.Concrete.MilvaToken> LoginAsync()
    {
        var response = await _factory.CreateClient().PostAsJsonAsync($"{_accountUrl}/login", new LoginCommand
        {
            UserName = "rootuser",
            Password = "defaultpass",
            DeviceId = _deviceId
        });

        var result = await response.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
        result.IsSuccess.Should().BeTrue();

        return result.Data.Token;
    }

    private async Task<Response<LoginResponseDto>> RefreshAsync(Milvasoft.Identity.Concrete.MilvaToken token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);

        var response = await client.PostAsJsonAsync($"{_accountUrl}/login/refresh", new RefreshLoginCommand
        {
            UserName = "rootuser",
            RefreshToken = token.RefreshToken,
            DeviceId = _deviceId
        });

        return await response.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
    }

    private async Task<Response> LogoutAsync(string accessToken)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var response = await client.PostAsJsonAsync($"{_accountUrl}/logout", new LogoutCommand { UserName = "rootuser", DeviceId = _deviceId });

        return await response.Content.ReadFromJsonAsync<Response>();
    }

    private async Task<UserSession> ReadSessionAsync()
    {
        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        return await dbContext.UserSessions.AsNoTracking().SingleAsync(s => s.UserName == "rootuser" && s.DeviceId == _deviceId);
    }
}
