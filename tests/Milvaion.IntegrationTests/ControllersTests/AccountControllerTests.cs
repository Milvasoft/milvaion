using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.AccountDtos;
using Milvaion.Application.Features.Account.Login;
using Milvaion.Application.Utils.Constants;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Milvasoft.Identity.Abstract;
using Milvasoft.Identity.Concrete;
using Milvasoft.Identity.Concrete.Options;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Net;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for controllers.")]
public class AccountControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    #region Login

    [Fact]
    public async Task LoginAsync_WithInvalidUsernameAndPassword_ShouldNotLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "admin",
            Password = "admin",
            DeviceId = "device-id"
        };

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().BeNull();
        loginResult.IsSuccess.Should().BeFalse();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("en-US", "The user name or password is wrong.")]
    [InlineData("tr-TR", "Kullanıcı adı veya parola hatalı.")]
    public async Task LoginAsync_Refused_ShouldSaySoPlainly_AndTheSameForEveryReason(string culture, string expected)
    {
        // Arrange
        await SeedRootUserAndSuperAdminRoleAsync();

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        dbContext.AddRange(new User { UserName = "known", PasswordHash = "AQAAAAEAACcQAAAAEJ9" },
                           new User { UserName = "locked", PasswordHash = "AQAAAAEAACcQAAAAEJ9", LockoutEnabled = true, LockoutEnd = DateTimeOffset.UtcNow.AddHours(1) },
                           new User { UserName = "external", Provider = ExternalProvider.Oidc, Issuer = "https://idp.example.com", ExternalSubject = "1" },
                           new User { UserName = "directory", Provider = ExternalProvider.Ldap, Issuer = "ldap.example.com", ExternalSubject = "2" });

        await dbContext.SaveChangesAsync();

        foreach (var userName in new[] { "unknown", "known", "locked", "external", "directory", GlobalConstant.RootUsername })
        {
            var client = _factory.CreateClient();
            client.DefaultRequestHeaders.Add("Accept-Language", culture);

            // Act
            var httpResponse = await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", new LoginCommand { UserName = userName, Password = "Wrong-password-1", DeviceId = "device-id" });
            var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

            // Assert
            httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
            loginResult.IsSuccess.Should().BeFalse();
            loginResult.Data.Should().BeNull();
            loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
            loginResult.Messages.Should().ContainSingle().Which.Message.Should().Be(expected, $"{userName} must not be told apart");
        }
    }

    [Fact]
    public async Task LoginAsync_Refused_ShouldDoTheSameHashingWork_ForUnknownExternalAndWrongPassword()
    {
        // Arrange
        await SeedRootUserAndSuperAdminRoleAsync();

        await using var scope = _factory.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var hasher = new CountingPasswordHasher(services.GetRequiredService<Lazy<IMilvaPasswordHasher>>().Value);

        var dbContext = services.GetRequiredService<MilvaionDbContext>();

        dbContext.AddRange(new User { UserName = "known", PasswordHash = hasher.HashPassword("Right-password-1") },
                           new User { UserName = "external", Provider = ExternalProvider.Oidc, Issuer = "https://idp.example.com", ExternalSubject = "1" });

        await dbContext.SaveChangesAsync();

        var userManager = new MilvaUserManager<User, int>(services.GetRequiredService<Lazy<IDataProtectionProvider>>(),
                                                          services.GetRequiredService<MilvaIdentityOptions>(),
                                                          new Lazy<IMilvaPasswordHasher>(hasher));

        var handler = ActivatorUtilities.CreateInstance<LoginCommandHandler>(services, userManager, new Lazy<IMilvaPasswordHasher>(hasher));

        foreach (var userName in new[] { "known", "unknown", "external" })
        {
            hasher.Verified.Clear();

            // Act
            var result = await handler.Handle(new LoginCommand { UserName = userName, Password = "Wrong-password-1", DeviceId = "device-id" }, CancellationToken.None);

            // Assert
            result.IsSuccess.Should().BeFalse();
            hasher.Verified.Should().ContainSingle($"{userName} must cost one password verification, like a wrong password")
                           .Which.Length.Should().Be(dbContext.Users.Single(u => u.UserName == "known").PasswordHash.Length, "the dummy hash uses the same hasher settings");
        }
    }

    private sealed class CountingPasswordHasher(IMilvaPasswordHasher inner) : IMilvaPasswordHasher
    {
        public List<string> Verified { get; } = [];

        public string HashPassword(string password) => inner.HashPassword(password);

        public bool VerifyHashedPassword(string hashedPassword, string providedPassword)
        {
            Verified.Add(hashedPassword);
            return inner.VerifyHashedPassword(hashedPassword, providedPassword);
        }

        public PasswordVerificationResult VerifyHashedPasswordWithRehashCheck(string hashedPassword, string providedPassword)
        {
            Verified.Add(hashedPassword);
            return inner.VerifyHashedPasswordWithRehashCheck(hashedPassword, providedPassword);
        }
    }

    [Fact]
    public async Task LoginAsync_WithValidUsernameButInvalidPassword_ShouldNotLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEJ9"
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().BeNull();
        loginResult.IsSuccess.Should().BeFalse();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LoginAsync_WithValidUsernameButInvalidPasswordAndFailedMaxLockoutCount_ShouldNotLoginAndLockUser()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEJ9",
            LockoutEnabled = true,
            AccessFailedCount = 0
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var client = _factory.CreateClientWithLanguageHeader("en-US");
        await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);

        var beforeLockHttpResponse = await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var beforeLockLoginResult = await beforeLockHttpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
        var userBeforeLockout = await dbContext.Users.FirstOrDefaultAsync();

        var lockHttpResponse = await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var lockLoginResult = await lockHttpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
        var userOnLockout = await dbContext.Users.FirstOrDefaultAsync();

        var afterLockHttpResponse = await client.PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var afterLockLoginResult = await afterLockHttpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();
        var userAfterLockout = await dbContext.Users.FirstOrDefaultAsync();

        // Arrange
        beforeLockHttpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        beforeLockLoginResult.Should().NotBeNull();
        beforeLockLoginResult.Messages[0].Message.Should().NotContain("locked", "a wrong password must look the same as an unknown user");
        beforeLockLoginResult.Data.Should().BeNull();
        beforeLockLoginResult.IsSuccess.Should().BeFalse();
        beforeLockLoginResult.IsCachedData.Should().BeFalse();
        beforeLockLoginResult.Metadatas.Should().BeEmpty();
        beforeLockLoginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);

        userBeforeLockout.Should().NotBeNull();
        userBeforeLockout.LockoutEnabled.Should().BeTrue();
        userBeforeLockout.AccessFailedCount.Should().Be(4);
        userBeforeLockout.LockoutEnd.Should().BeNull();

        lockHttpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        lockLoginResult.Should().NotBeNull();
        lockLoginResult.Messages[0].Message.Should().NotContain("locked");
        lockLoginResult.Data.Should().BeNull();
        lockLoginResult.IsSuccess.Should().BeFalse();
        lockLoginResult.IsCachedData.Should().BeFalse();
        lockLoginResult.Metadatas.Should().BeEmpty();
        lockLoginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);

        userOnLockout.Should().NotBeNull();
        userOnLockout.LockoutEnabled.Should().BeTrue();
        userOnLockout.AccessFailedCount.Should().Be(0);
        userOnLockout.LockoutEnd.Should().NotBeNull();

        afterLockHttpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        afterLockLoginResult.Should().NotBeNull();
        afterLockLoginResult.Messages[0].Message.Should().NotContain("locked");
        afterLockLoginResult.Data.Should().BeNull();
        afterLockLoginResult.IsSuccess.Should().BeFalse();
        afterLockLoginResult.IsCachedData.Should().BeFalse();
        afterLockLoginResult.Metadatas.Should().BeEmpty();
        afterLockLoginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);

        userAfterLockout.Should().NotBeNull();
        userAfterLockout.LockoutEnabled.Should().BeTrue();
        userAfterLockout.AccessFailedCount.Should().Be(0);
        userAfterLockout.LockoutEnd.Should().NotBeNull();
    }

    [Fact]
    public async Task LoginAsync_WithLockedUser_ShouldNotLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEIMgDN79W03UXM/6VMhU4ua5i6DRRmS/kj77Jdfi1vjxSUnugS7ZF1CszYSLuhKvpw==",
            LockoutEnabled = true,
            AccessFailedCount = 25,
            LockoutEnd = DateTime.UtcNow.AddMinutes(10)
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().BeNull();
        loginResult.IsSuccess.Should().BeFalse();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LoginAsync_WithLockedUserButSuccessfullLogin_ShouldLoginAndResetLockout()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEIMgDN79W03UXM/6VMhU4ua5i6DRRmS/kj77Jdfi1vjxSUnugS7ZF1CszYSLuhKvpw==",
            LockoutEnabled = true,
            AccessFailedCount = 25,
            LockoutEnd = DateTime.UtcNow.AddMinutes(-1)
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().NotBeNull();
        loginResult.Data.Token.Should().NotBeNull();
        loginResult.Data.Token.ExpiresIn.Should().NotBe(0);
        loginResult.Data.Token.RefreshTokenExpiresIn.Should().NotBe(0);
        loginResult.Data.Token.RefreshToken.Should().NotBeNull();
        loginResult.Data.Token.TokenType.Should().Be("Bearer");
        loginResult.Data.Token.Scope.Should().Be("Milvaion");
        loginResult.Data.Token.SessionState.Should().BeNull();
        loginResult.Data.AccessibleMenuItems.Should().BeNullOrEmpty();
        loginResult.Data.PageInformations.Should().BeNullOrEmpty();

        loginResult.IsSuccess.Should().BeTrue();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.OK);

        user = await dbContext.Users.FirstOrDefaultAsync();
        user.Should().NotBeNull();
        user.LockoutEnabled.Should().BeTrue();
        user.LockoutEnd.Should().BeNull();
        user.AccessFailedCount.Should().Be(0);
    }

    [Fact]
    public async Task LoginAsync_WithValidUsernameAndPasswordButInvalidDeviceId_ShouldNotLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = ""
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEJ9"
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().BeNull();
        loginResult.IsSuccess.Should().BeFalse();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task LoginAsync_WithValidCredentials_ShouldLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "bugrakosen",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        var user = new User
        {
            UserName = "bugrakosen",
            PasswordHash = "AQAAAAEAACcQAAAAEIMgDN79W03UXM/6VMhU4ua5i6DRRmS/kj77Jdfi1vjxSUnugS7ZF1CszYSLuhKvpw=="
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().NotBeNull();
        loginResult.Data.Token.Should().NotBeNull();
        loginResult.Data.Token.ExpiresIn.Should().NotBe(0);
        loginResult.Data.Token.RefreshTokenExpiresIn.Should().NotBe(0);
        loginResult.Data.Token.RefreshToken.Should().NotBeNull();
        loginResult.Data.Token.TokenType.Should().Be("Bearer");
        loginResult.Data.Token.Scope.Should().Be("Milvaion");
        loginResult.Data.Token.SessionState.Should().BeNull();
        loginResult.Data.AccessibleMenuItems.Should().BeNullOrEmpty();
        loginResult.Data.PageInformations.Should().BeNullOrEmpty();

        loginResult.IsSuccess.Should().BeTrue();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.OK);
    }

    [Fact]
    public async Task LoginAsync_WithExternallyManagedUser_ShouldNotLogin()
    {
        // Arrange
        var request = new LoginCommand
        {
            UserName = "externaluser",
            Password = "string",
            DeviceId = "device-id"
        };

        var dbContext = _serviceProvider.GetRequiredService<MilvaionDbContext>();

        // An OIDC/LDAP user has no usable local password even if a hash is present: local login must be rejected.
        var user = new User
        {
            UserName = "externaluser",
            PasswordHash = "AQAAAAEAACcQAAAAEIMgDN79W03UXM/6VMhU4ua5i6DRRmS/kj77Jdfi1vjxSUnugS7ZF1CszYSLuhKvpw==",
            Provider = ExternalProvider.Oidc,
            Issuer = "https://idp.example.com/realms/milvaion",
            ExternalSubject = "external-subject"
        };

        await dbContext.AddAsync(user);
        await dbContext.SaveChangesAsync();

        // Act
        var httpResponse = await _factory.CreateClient().PostAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/login", request);
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<LoginResponseDto>>();

        // Assert
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().BeNull();
        loginResult.IsSuccess.Should().BeFalse();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.BadRequest);
    }

    #endregion

    #region AccountDetailsAsync

    [Fact]
    public async Task AccountDetailsAsync_WithLoggedInUser_ShouldReturnAccountDetails()
    {
        // Arrange
        var user = await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();

        // Act
        var httpResponse = await client.GetAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/detail?UserId={user.Id}");
        var loginResult = await httpResponse.Content.ReadFromJsonAsync<Response<AccountDetailDto>>();

        // Arrange
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        loginResult.Should().NotBeNull();
        loginResult.Data.Should().NotBeNull();

        loginResult.IsSuccess.Should().BeTrue();
        loginResult.IsCachedData.Should().BeFalse();
        loginResult.Metadatas.Should().BeEmpty();
        loginResult.StatusCode.Should().Be((int)HttpStatusCode.OK);
    }

    [Fact]
    public async Task AccountDetailsAsync_WithoutUserId_ShouldResolveAccountFromToken()
    {
        // Arrange
        var user = await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();

        // Act - SSO/OIDC users have no local user id to send; the account must be resolved from the authenticated identity.
        var httpResponse = await client.GetAsync($"{GlobalConstant.RoutePrefix}/v1.0/account/detail");
        var detailResult = await httpResponse.Content.ReadFromJsonAsync<Response<AccountDetailDto>>();

        // Assert
        httpResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        detailResult.Should().NotBeNull();
        detailResult.Data.Should().NotBeNull();
        detailResult.Data.Id.Should().Be(user.Id);
        detailResult.Data.UserName.Should().Be(user.UserName);
        detailResult.IsSuccess.Should().BeTrue();
        detailResult.StatusCode.Should().Be((int)HttpStatusCode.OK);
    }

    #endregion
}