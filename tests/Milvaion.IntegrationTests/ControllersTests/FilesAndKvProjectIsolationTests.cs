using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Dtos.KvDtos;
using Milvaion.Application.Features.KeyValue;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain.Enums;
using Milvaion.Domain;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Helpers;
using Milvasoft.Identity.Abstract;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Files and the key/value store belong to a project: a caller of one project must neither see, change nor delete what
/// another project holds, even with the id, the ref or the key in hand.
/// </summary>
/// <remarks>
/// <c>alice</c> has the permissions through a global role (the Default project); <c>bob</c> through a project role in beta.
/// </remarks>
[Collection(nameof(ProjectsTestCollection))]
[Trait("Controller Integration Tests", "Cross-project isolation of files and the key/value store.")]
public class FilesAndKvProjectIsolationTests(ProjectsWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _filesUrl = $"{GlobalConstant.RoutePrefix}/v1.0/files";
    private const string _kvUrl = $"{GlobalConstant.RoutePrefix}/v1.0/kv";
    private const string _betaSlug = "beta";

    private static readonly string[] _permissions =
    [
        PermissionCatalog.ScheduledJobManagement.Detail,
        PermissionCatalog.ScheduledJobManagement.Create,
        PermissionCatalog.ScheduledJobManagement.Delete,
        PermissionCatalog.KvStoreManagement.List,
        PermissionCatalog.KvStoreManagement.Update,
        PermissionCatalog.KvStoreManagement.Delete,
    ];

    private int _betaId;

    private IFileStore Store => _factory.Services.GetRequiredService<IFileStore>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();

        var db = GetDbContext();
        var beta = new Project { Slug = _betaSlug, Name = "Beta", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };

        db.Projects.Add(beta);
        await db.SaveChangesAsync();

        _betaId = beta.Id;

        var permissions = _permissions.Select((permission, index) => new Permission
        {
            Id = 300 + index,
            Name = permission.Split('.')[1],
            NormalizedName = permission.Split('.')[1].MilvaNormalize(),
            Description = permission,
            PermissionGroup = permission.Split('.')[0],
            PermissionGroupDescription = permission
        }).ToList();

        db.Permissions.AddRange(permissions);

        var globalRole = new Role { Name = "AliceRole", Scope = RoleScope.Instance, CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername, RolePermissionRelations = [.. permissions.Select(p => new RolePermissionRelation { PermissionId = p.Id })] };
        var projectRole = new Role { Name = "Beta Files", Scope = RoleScope.Project, CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername, RolePermissionRelations = [.. permissions.Select(p => new RolePermissionRelation { PermissionId = p.Id })] };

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

        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = beta.Id, UserId = bob.Id, RoleId = projectRole.Id, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    public override async Task DisposeAsync()
    {
        var keys = new List<string>();

        // Only the uploads of these tests: the store is shared with tests running in parallel, whose run files must stay.
        await foreach (var item in Store.ListAsync(string.Empty))
            if (item.Key.Contains("/uploads/", StringComparison.Ordinal))
                keys.Add(item.Key);

        foreach (var key in keys)
            await Store.DeleteAsync(key);

        await base.DisposeAsync();
    }

    private async Task<HttpClient> LoginInProjectAsync(string userName, string projectSlug)
    {
        var client = await _factory.CreateClient().LoginAsync(userName);

        client.DefaultRequestHeaders.Add(ProjectResolution.HeaderName, projectSlug);

        return client;
    }

    private static async Task<StoredFileDto> UploadAsync(HttpClient client, string name, string content)
    {
        var form = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes(content)) { Headers = { ContentType = MediaTypeHeaderValue.Parse("text/plain") } }, "file", name } };
        var response = await client.PostAsync($"{_filesUrl}/upload", form);
        var body = await response.Content.ReadFromJsonAsync<Response<StoredFileDto>>();

        body.IsSuccess.Should().BeTrue(await response.Content.ReadAsStringAsync());

        return body.Data;
    }

    private static async Task<bool> SucceedsAsync<T>(HttpResponseMessage response)
        => response.IsSuccessStatusCode && (await response.Content.ReadFromJsonAsync<Response<T>>()).IsSuccess;

    #region Files

    [Fact]
    public async Task AFileOfOneProject_ShouldBeInvisibleToTheOther_ByIdAndByRef()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var alpha = await UploadAsync(alice, "alpha.txt", "alpha secret");

        alpha.Ref.Should().StartWith($"milvaion://{ProjectDefaults.DefaultProjectSlug}/");

        (await SucceedsAsync<StoredFileDto>(await bob.GetAsync($"{_filesUrl}/file?fileId={alpha.Id}"))).Should().BeFalse();
        (await SucceedsAsync<FileDownloadUrlResponse>(await bob.GetAsync($"{_filesUrl}/download/url?fileId={alpha.Id}"))).Should().BeFalse();
        (await SucceedsAsync<FileDownloadUrlResponse>(await bob.GetAsync($"{_filesUrl}/download/url?ref={Uri.EscapeDataString(alpha.Ref)}"))).Should().BeFalse("a ref names a project, but the caller's project decides");

        var byId = await bob.GetAsync($"{_filesUrl}/download?fileId={alpha.Id}");
        var byRef = await bob.GetAsync($"{_filesUrl}/download?ref={Uri.EscapeDataString(alpha.Ref)}");

        byId.StatusCode.Should().Be(HttpStatusCode.NotFound);
        byRef.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await byId.Content.ReadAsStringAsync()).Should().NotContain("alpha secret");

        (await alice.GetStringAsync($"{_filesUrl}/download?fileId={alpha.Id}")).Should().Be("alpha secret");
    }

    [Fact]
    public async Task AFileOfAnotherProject_ShouldNotBeDeletable_AndStayIntact()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var alpha = await UploadAsync(alice, "alpha.txt", "keep me");

        (await SucceedsAsync<Guid>(await bob.DeleteAsync($"{_filesUrl}/file?fileId={alpha.Id}"))).Should().BeFalse();
        (await alice.GetStringAsync($"{_filesUrl}/download?fileId={alpha.Id}")).Should().Be("keep me");
        (await GetDbContext().StoredFiles.AsNoTracking().CountAsync(f => f.Id == alpha.Id)).Should().Be(1);
    }

    [Fact]
    public async Task APendingUploadOfAnotherProject_ShouldNotBeCompletableOrListed()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var started = await (await alice.PostAsJsonAsync($"{_filesUrl}/upload/url", new FileUploadUrlRequest { Name = "pending.txt", Size = 3 })).Content.ReadFromJsonAsync<Response<FileUploadUrlResponse>>();

        started.IsSuccess.Should().BeTrue();

        var complete = await bob.PostAsJsonAsync($"{_filesUrl}/upload/complete", new FileUploadCompleteRequest { FileId = started.Data.FileId });

        (await SucceedsAsync<StoredFileDto>(complete)).Should().BeFalse();
    }

    [Fact]
    public async Task FilesOfEachProject_ShouldCarryTheirOwnSlugAndLiveUnderTheirOwnKeyPrefix()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        var alpha = await UploadAsync(alice, "same.txt", "a");
        var beta = await UploadAsync(bob, "same.txt", "b");

        beta.Ref.Should().StartWith($"milvaion://{_betaSlug}/");
        alpha.Id.Should().NotBe(beta.Id);

        var keys = new List<string>();

        // Only uploads: run files other tests leave in the shared store are not part of this test.
        await foreach (var item in Store.ListAsync(string.Empty))
            if (item.Key.Contains("/uploads/", StringComparison.Ordinal))
                keys.Add(item.Key);

        keys.Should().HaveCount(2);
        keys.Should().ContainSingle(k => k.StartsWith($"{ProjectDefaults.DefaultProjectId}/"));
        keys.Should().ContainSingle(k => k.StartsWith($"{_betaId}/"));

        (await bob.GetStringAsync($"{_filesUrl}/download?fileId={beta.Id}")).Should().Be("b");
        (await alice.GetAsync($"{_filesUrl}/download?fileId={beta.Id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AUserWhoIsNoMemberOfAProject_ShouldNotReachItsFiles()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var alpha = await UploadAsync(alice, "alpha.txt", "members only");

        // Bob is a member of beta only.
        var bobInDefault = await LoginInProjectAsync("bob", ProjectDefaults.DefaultProjectSlug);

        var response = await bobInDefault.GetAsync($"{_filesUrl}/download?fileId={alpha.Id}");

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("members only");
    }

    #endregion

    #region Key/value

    private static async Task<Response<KvEntryDto>> SetAsync(HttpClient client, string key, JsonNode value, string ns = null, long? expectedVersion = null)
        => await (await client.PutAsJsonAsync($"{_kvUrl}/entry", new SetKvEntryCommand { Namespace = ns, Key = key, Value = value, ExpectedVersion = expectedVersion })).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

    private static async Task<Response<KvEntryDto>> GetAsync(HttpClient client, string key)
        => await (await client.GetAsync($"{_kvUrl}/entry?key={key}")).Content.ReadFromJsonAsync<Response<KvEntryDto>>();

    [Fact]
    public async Task TheSameKey_ShouldHoldAnIndependentValueInEachProject()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        (await SetAsync(alice, "shared", JsonValue.Create("alpha"))).Data.Version.Should().Be(1);

        (await GetAsync(bob, "shared")).IsSuccess.Should().BeFalse("beta has no such key yet");

        var inBeta = await SetAsync(bob, "shared", JsonValue.Create("beta"), expectedVersion: 0);

        inBeta.IsSuccess.Should().BeTrue("only-if-absent is judged within the project");
        inBeta.Data.Version.Should().Be(1);

        (await GetAsync(alice, "shared")).Data.Value!.GetValue<string>().Should().Be("alpha");
        (await GetAsync(bob, "shared")).Data.Value!.GetValue<string>().Should().Be("beta");
    }

    [Fact]
    public async Task Increment_Delete_List_AndNamespaces_ShouldStayInsideTheProject()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);
        var bob = await LoginInProjectAsync("bob", _betaSlug);

        await SetAsync(alice, "only-alpha", JsonValue.Create(1), "alpha-ns");
        await SetAsync(bob, "only-beta", JsonValue.Create(1), "beta-ns");

        await alice.PostAsJsonAsync($"{_kvUrl}/entry/increment", new IncrementKvEntryCommand { Key = "counter", By = 5 });
        await bob.PostAsJsonAsync($"{_kvUrl}/entry/increment", new IncrementKvEntryCommand { Key = "counter", By = 1 });

        (await GetAsync(alice, "counter")).Data.Value!.GetValue<int>().Should().Be(5);
        (await GetAsync(bob, "counter")).Data.Value!.GetValue<int>().Should().Be(1);

        // Deleting a key that exists in the other project only finds nothing.
        var foreignDelete = await bob.DeleteAsync($"{_kvUrl}/entry?key=only-alpha&namespace=alpha-ns");

        (await foreignDelete.Content.ReadFromJsonAsync<Response<KvEntryDto>>()).Messages.Single().Message.Should().StartWith("NotFound:");
        (await alice.GetAsync($"{_kvUrl}/entry?key=only-alpha&namespace=alpha-ns")).StatusCode.Should().Be(HttpStatusCode.OK);

        var bobList = await (await bob.PatchAsJsonAsync(_kvUrl, new GetKvEntryListQuery { PageNumber = 1, RowCount = 50 })).Content.ReadFromJsonAsync<ListResponse<KvEntryListDto>>();
        var aliceList = await (await alice.PatchAsJsonAsync(_kvUrl, new GetKvEntryListQuery { PageNumber = 1, RowCount = 50 })).Content.ReadFromJsonAsync<ListResponse<KvEntryListDto>>();

        bobList.Data.Select(e => e.Key).Should().BeEquivalentTo("only-beta", "counter");
        aliceList.Data.Select(e => e.Key).Should().BeEquivalentTo("only-alpha", "counter");

        var bobNamespaces = await (await bob.GetAsync($"{_kvUrl}/namespaces")).Content.ReadFromJsonAsync<Response<List<KvNamespaceDto>>>();

        bobNamespaces.Data.Select(n => n.Namespace).Should().BeEquivalentTo("beta-ns", "default");
    }

    [Fact]
    public async Task AUserWhoIsNoMemberOfAProject_ShouldNotReachItsKeys()
    {
        var alice = await LoginInProjectAsync("alice", ProjectDefaults.DefaultProjectSlug);

        await SetAsync(alice, "private", JsonValue.Create("members only"));

        var bobInDefault = await LoginInProjectAsync("bob", ProjectDefaults.DefaultProjectSlug);
        var response = await bobInDefault.GetAsync($"{_kvUrl}/entry?key=private");

        response.StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("members only");
        (await bobInDefault.PutAsJsonAsync($"{_kvUrl}/entry", new SetKvEntryCommand { Key = "private", Value = JsonValue.Create("overwritten") })).StatusCode.Should().NotBe(HttpStatusCode.OK);
        (await GetAsync(alice, "private")).Data.Value!.GetValue<string>().Should().Be("members only");
    }

    #endregion
}
