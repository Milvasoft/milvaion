using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// What a user, or the operator, of an external identity provider must not be able to do.
/// </summary>
[Collection(nameof(OidcTestCollection))]
[Trait("Controller Integration Tests", "Attacks on external sign-in.")]
public class ExternalIdentitySecurityTests(OidcWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _root = $"{GlobalConstant.RoutePrefix}/v1.0";

    private readonly OidcWebApplicationFactory _oidc = factory;

    [Fact]
    public async Task UserNameInTheToken_ShouldNotImpersonateAnotherAccount()
    {
        await SeedRootUserAndSuperAdminRoleAsync();

        (await AccountDetailAsync(Token("user-1", "jane"))).Should().Contain("\"userName\":\"jane\"");

        // Taken by the root user, so the account keeps its name. The request must not run under the claimed one.
        (await AccountDetailAsync(Token("user-1", GlobalConstant.RootUsername))).Should().Contain("\"userName\":\"jane\"").And.NotContain($"\"userName\":\"{GlobalConstant.RootUsername}\"");
    }

    [Fact]
    public async Task TokenWithoutASubject_ShouldNotKeepItsOwnPermissions()
    {
        var token = _oidc.CreateToken(new Claim("preferred_username", "mallory"),
                                      new Claim(ClaimTypes.Role, PermissionCatalog.App.SuperAdmin));

        var response = await Client(token).PatchAsync($"{_root}/users", new StringContent("{}", Encoding.UTF8, "application/json"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ApiKeyClaimsInTheToken_ShouldNotChooseTheProject()
    {
        var reader = await SeedUserWithPermissionsAsync("Reader", permissions: PermissionCatalog.ScheduledJobManagement.List);
        var db = GetDbContext();

        // The mapping of the fake provider names ReaderRole, the role seeded with the user.
        reader.Should().NotBeNull();

        var beta = new Project { Slug = "beta", Name = "Beta", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };
        db.Projects.Add(beta);
        await db.SaveChangesAsync();

        db.ScheduledJobs.Add(NewJob(ProjectDefaults.DefaultProjectId, "ALPHAMARK"));
        db.ScheduledJobs.Add(NewJob(beta.Id, "BETAMARK"));
        await db.SaveChangesAsync();

        (await ListJobsAsync(Token("user-2", "mallory", "reader"))).Should().Contain("ALPHAMARK").And.NotContain("BETAMARK");

        (await ListJobsAsync(Token("user-2", "mallory", "reader", new Claim("akid", "1"), new Claim("akpid", beta.Id.ToString())))).Should().NotContain("BETAMARK");
    }

    [Fact]
    public async Task IssuerAndSubject_ShouldNotCollideInTheClaimsCache()
    {
        var tag = Guid.NewGuid().ToString("N");

        var victim = await ResolveCachedAsync(Descriptor(ExternalProvider.Oidc, $"https://{tag}:8443", "alice", "alice"));
        var attacker = await ResolveCachedAsync(Descriptor(ExternalProvider.Oidc, $"https://{tag}", "8443:alice", "mallory"));

        UserId(attacker).Should().NotBe(UserId(victim));
    }

    [Fact]
    public async Task GroupNameWithAComma_ShouldNotServeTheClaimsOfTwoGroups()
    {
        await SeedUserWithPermissionsAsync("ops", permissions: PermissionCatalog.ScheduledJobManagement.List);

        var issuer = $"https://{Guid.NewGuid():N}";
        var mapped = Descriptor(ExternalProvider.Oidc, issuer, "s", "comma") with { RoleNames = ["a"], LocalRoleNames = ["opsRole"] };

        (await ResolveCachedAsync(mapped)).Should().Contain(c => c.Type == ClaimTypes.Role);
        (await ResolveCachedAsync(mapped with { RoleNames = ["a,opsRole"], LocalRoleNames = [] })).Should().NotContain(c => c.Type == ClaimTypes.Role);
        (await ResolveCachedAsync(mapped with { RoleNames = ["a", "opsRole"], LocalRoleNames = [] })).Should().NotContain(c => c.Type == ClaimTypes.Role, "a group named like a local role grants nothing");
    }

    [Fact]
    public async Task OidcIdentity_ShouldNotTakeOverADirectoryAccount()
    {
        var directory = await ResolveAsync(Descriptor(ExternalProvider.Ldap, "ldap.example.com", "cn=jane", "jane"));

        var takeOver = async () => await ResolveAsync(Descriptor(ExternalProvider.Oidc, "ldap.example.com", "cn=jane", "mallory"));

        try
        {
            UserId(await takeOver()).Should().NotBe(UserId(directory));
        }
        catch (DbUpdateException)
        {
            // Refused by the unique index: also fine.
        }
    }

    [Fact]
    public async Task DirectoryUserWhoLeftAGroup_ShouldLoseItsStoredRole()
    {
        var before = Descriptor(ExternalProvider.Ldap, "ldap.example.com", "cn=jane", "jane") with { RoleNames = ["operators", "staff"] };

        var id = UserId(await ResolveAsync(before));
        (await StoredRolesAsync(id)).Should().BeEquivalentTo("operators", "staff");

        // The token of a directory user is built from the stored roles.
        await ResolveAsync(before with { RoleNames = ["staff", "auditors"] });

        (await StoredRolesAsync(id)).Should().BeEquivalentTo("staff", "auditors");
    }

    private static ExternalIdentityDescriptor Descriptor(ExternalProvider provider, string issuer, string subject, string userName)
        => new() { Provider = provider, Issuer = issuer, Subject = subject, UserName = userName, RoleOwner = issuer }; // Sign-in sets the owner to the directory host or the OIDC authority.

    private static string UserId(IEnumerable<Claim> claims) => claims.Single(c => c.Type == MilvaionClaimTypes.UserId).Value;

    private async Task<IReadOnlyList<Claim>> ResolveAsync(ExternalIdentityDescriptor descriptor)
    {
        await using var scope = _factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<IExternalIdentityService>().ResolveAndBuildClaimsAsync(descriptor);
    }

    private async Task<IReadOnlyList<Claim>> ResolveCachedAsync(ExternalIdentityDescriptor descriptor)
    {
        await using var scope = _factory.Services.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<IExternalIdentityService>().GetOrBuildClaimsAsync(descriptor);
    }

    private async Task<List<string>> StoredRolesAsync(string userId)
    {
        var id = int.Parse(userId, System.Globalization.CultureInfo.InvariantCulture);

        return await GetDbContext().UserRoleRelations.Where(r => r.UserId == id).Select(r => r.Role.Name).ToListAsync();
    }

    private string Token(string subject, string userName, string role = "nobody", params Claim[] extra)
        => _oidc.CreateToken([new("sub", subject), new("preferred_username", userName), new("roles", role), .. extra]);

    private HttpClient Client(string token)
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client;
    }

    private async Task<string> AccountDetailAsync(string token) => await (await Client(token).GetAsync($"{_root}/account/detail")).Content.ReadAsStringAsync();

    private async Task<string> ListJobsAsync(string token)
        => await (await Client(token).PatchAsync($"{_root}/jobs", new StringContent("{}", Encoding.UTF8, "application/json"))).Content.ReadAsStringAsync();

    private static ScheduledJob NewJob(int projectId, string marker) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = projectId,
        DisplayName = marker,
        JobNameInWorker = marker,
        WorkerId = "worker",
        ExecuteAt = DateTime.UtcNow.AddDays(1),
        CreationDate = DateTime.UtcNow,
        CreatorUserName = GlobalConstant.SystemUsername
    };
}
