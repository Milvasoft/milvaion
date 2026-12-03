using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Core.Helpers;
using Milvasoft.Identity.Abstract;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Managing projects through the API: creating, archiving and deleting them, their members, the permissions that guard
/// them, and moving jobs and workflows between them.
/// </summary>
/// <remarks>
/// Every security test here fails when the check it names is taken out: the membership a test grants is the only way in,
/// and each refusal is checked together with the data it protects.
/// </remarks>
[Collection(nameof(ProjectsTestCollection))]
[Trait("Controller Integration Tests", "Project management.")]
public class ProjectManagementTests(ProjectsWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0";
    private const string _defaultMarker = "DEFAULTMARK";
    private const string _retailMarker = "RETAILMARK";

    private int _nextPermissionId = 700;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SeedRootUserAndSuperAdminRoleAsync();
    }

    #region Projects

    [Fact]
    public async Task CreateProject_CheckesSlugAndName_AndListsIt()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);

        var id = await CreateProjectAsync(root, "Retail", "retail");

        var (ok, _) = await SendAsync(root, HttpMethod.Post, "projects/project", new { name = "Retail", slug = "retail-2" });
        ok.Should().BeFalse("names are unique");

        (ok, _) = await SendAsync(root, HttpMethod.Post, "projects/project", new { name = "Shop", slug = "retail" });
        ok.Should().BeFalse("slugs are unique");

        foreach (var slug in new[] { "Retail X", "all", "-x", "a" })
        {
            (ok, _) = await SendAsync(root, HttpMethod.Post, "projects/project", new { name = $"N {slug}", slug });
            ok.Should().BeFalse($"'{slug}' is not a usable slug");
        }

        var (_, list) = await SendAsync(root, HttpMethod.Get, "projects");

        list.Should().Contain("\"retail\"").And.Contain("\"default\"");

        var project = await GetDbContext().Projects.SingleAsync(p => p.Id == id);
        project.Name.Should().Be("Retail");
        project.IsDefault.Should().BeFalse();

        (await GetDbContext().ActivityLogs.IgnoreQueryFilters().AnyAsync(a => a.Activity == UserActivity.CreateProject)).Should().BeTrue();
    }

    [Fact]
    public async Task DefaultProject_CannotBeArchivedOrDeleted()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);

        (await SendAsync(root, HttpMethod.Put, "projects/project/archive", new { id = ProjectDefaults.DefaultProjectId })).Ok.Should().BeFalse();
        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={ProjectDefaults.DefaultProjectId}&ConfirmSlug=default")).Ok.Should().BeFalse();

        (await GetDbContext().Projects.SingleAsync(p => p.Id == ProjectDefaults.DefaultProjectId)).ArchivedAt.Should().BeNull();
    }

    [Fact]
    public async Task ProjectWithData_IsDeletedOnlyArchived_AndWithItsSlug()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var id = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(id, _retailMarker);

        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={id}&ConfirmSlug=retail")).Ok.Should().BeFalse("it is not archived");

        (await SendAsync(root, HttpMethod.Put, "projects/project/archive", new { id })).Ok.Should().BeTrue();

        // Archived: read-only.
        var inRetail = await LoginAsync(GlobalConstant.RootUsername, "retail");
        (await inRetail.PostAsJsonAsync($"{_baseUrl}/jobs/job", new { displayName = "x" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={id}")).Ok.Should().BeFalse("the slug was not typed");
        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={id}&ConfirmSlug=RETAIL")).Ok.Should().BeFalse("the slug must match exactly");

        (await GetDbContext().ScheduledJobs.IgnoreQueryFilters().AnyAsync(j => j.Id == data.JobId)).Should().BeTrue("nothing is deleted before the confirmation");

        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={id}&ConfirmSlug=retail")).Ok.Should().BeTrue();

        var db = GetDbContext();
        (await db.Projects.AnyAsync(p => p.Id == id)).Should().BeFalse();
        (await db.ScheduledJobs.IgnoreQueryFilters().AnyAsync(j => j.ProjectId == id)).Should().BeFalse();
        (await db.JobOccurrences.IgnoreQueryFilters().AnyAsync(o => o.Id == data.OccurrenceId)).Should().BeFalse();
        (await db.JobOccurrenceLogs.IgnoreQueryFilters().AnyAsync(l => l.OccurrenceId == data.OccurrenceId)).Should().BeFalse();
        (await db.Workflows.IgnoreQueryFilters().AnyAsync(w => w.ProjectId == id)).Should().BeFalse();
        (await db.Secrets.IgnoreQueryFilters().AnyAsync(s => s.ProjectId == id)).Should().BeFalse();

        // The Default project's data is untouched.
        (await db.Projects.AnyAsync(p => p.Id == ProjectDefaults.DefaultProjectId)).Should().BeTrue();
    }

    [Fact]
    public async Task EmptyProject_IsDeletedAtOnce()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var id = await CreateProjectAsync(root, "Empty", "empty");

        (await SendAsync(root, HttpMethod.Delete, $"projects/project?Id={id}")).Ok.Should().BeTrue();

        (await GetDbContext().Projects.AnyAsync(p => p.Id == id)).Should().BeFalse();
    }

    [Fact]
    public async Task OnlyProjectManagers_CreateListOrChangeProjects()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var id = await CreateProjectAsync(root, "Retail", "retail");

        await SeedUserWithPermissionsAsync("erin", "defaultpass", PermissionCatalog.ProjectManagement.List);
        await SeedUserAsync("carol");

        var carol = await LoginAsync("carol");
        var erin = await LoginAsync("erin");

        (await SendRawAsync(carol, HttpMethod.Get, "projects")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendRawAsync(carol, HttpMethod.Post, "projects/project", new { name = "Mine", slug = "mine" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendRawAsync(carol, HttpMethod.Put, "projects/project/archive", new { id })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendRawAsync(carol, HttpMethod.Delete, $"projects/project?Id={id}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendRawAsync(carol, HttpMethod.Put, "projects/feature", new { enabled = false })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await SendRawAsync(erin, HttpMethod.Get, "projects")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await SendRawAsync(erin, HttpMethod.Post, "projects/project", new { name = "Mine", slug = "mine" })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await GetDbContext().Projects.CountAsync()).Should().Be(2);
        (await GetDbContext().Projects.SingleAsync(p => p.Id == id)).ArchivedAt.Should().BeNull();
    }

    [Fact]
    public async Task ProjectsSwitch_IsLockedWhileTheConfigurationSetsIt()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);

        var (ok, body) = await SendAsync(root, HttpMethod.Put, "projects/feature", new { enabled = false });

        ok.Should().BeFalse();
        body.Should().Contain("MilvaionConfig:Projects:Enabled");

        var (_, mine) = await SendAsync(root, HttpMethod.Get, "projects/mine");
        mine.Should().Contain("\"enabled\":true").And.Contain("\"source\":2");
    }

    #endregion

    #region Members

    [Fact]
    public async Task Membership_GrantsAccessToTheProjectOnly_AndRemovingItTakesItAway()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");

        await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker);
        await SeedDataAsync(retail, _retailMarker);

        var role = await SeedProjectRoleAsync("Retail Reader", PermissionCatalog.ScheduledJobManagement.List, PermissionCatalog.SecretManagement.List, PermissionCatalog.WorkflowManagement.List);
        var carol = await SeedUserAsync("carol");

        var carolInRetail = await LoginAsync("carol", "retail");

        (await SendRawAsync(carolInRetail, new HttpMethod("PATCH"), "jobs", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "carol is not a member yet");

        (await SendAsync(root, HttpMethod.Put, "projects/project/members", new { projectId = retail, userId = carol.Id, roleId = role })).Ok.Should().BeTrue();

        var jobs = await (await SendRawAsync(carolInRetail, new HttpMethod("PATCH"), "jobs", new { })).Content.ReadAsStringAsync();
        jobs.Should().Contain(_retailMarker).And.NotContain(_defaultMarker);

        var workflows = await (await SendRawAsync(carolInRetail, new HttpMethod("PATCH"), "workflows", new { })).Content.ReadAsStringAsync();
        workflows.Should().Contain(_retailMarker).And.NotContain(_defaultMarker);

        var secrets = await (await SendRawAsync(carolInRetail, new HttpMethod("PATCH"), "secrets", new { })).Content.ReadAsStringAsync();
        secrets.Should().Contain(_retailMarker.ToLowerInvariant()).And.NotContain(_defaultMarker.ToLowerInvariant());

        // The role grants nothing in the Default project, and the switcher lists only what carol can enter.
        (await SendRawAsync(await LoginAsync("carol"), new HttpMethod("PATCH"), "jobs", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var (_, mine) = await SendAsync(carolInRetail, HttpMethod.Get, "projects/mine");
        mine.Should().Contain("\"retail\"").And.Contain("ScheduledJobManagement.List").And.Contain("Retail Reader");

        (await SendAsync(root, HttpMethod.Delete, $"projects/project/members?ProjectId={retail}&UserId={carol.Id}")).Ok.Should().BeTrue();

        (await SendRawAsync(carolInRetail, new HttpMethod("PATCH"), "jobs", new { })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the membership is gone");
    }

    [Fact]
    public async Task OnlyProjectRoles_AreGivenThroughMemberships_AndProjectRolesHoldProjectPermissionsOnly()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var carol = await SeedUserAsync("carol");

        var ids = await SeedPermissionsAsync(PermissionCatalog.UserManagement.List, PermissionCatalog.ScheduledJobManagement.List);

        var db = GetDbContext();
        var instanceRole = new Role { Name = "Instance Ops", Scope = RoleScope.Instance, CreationDate = DateTime.UtcNow, RolePermissionRelations = [new() { PermissionId = ids[PermissionCatalog.UserManagement.List] }] };
        db.Roles.Add(instanceRole);
        await db.SaveChangesAsync();

        (await SendAsync(root, HttpMethod.Put, "projects/project/members", new { projectId = retail, userId = carol.Id, roleId = instanceRole.Id })).Ok.Should().BeFalse();

        (await SendAsync(root, HttpMethod.Post, "roles/role", new { name = "Mixed", scope = (int)RoleScope.Project, permissionIdList = ids.Values.ToList() })).Ok.Should().BeFalse("a project role holds project permissions only");

        var (ok, body) = await SendAsync(root, HttpMethod.Post, "roles/role", new { name = "Retail Reader", scope = (int)RoleScope.Project, permissionIdList = new[] { ids[PermissionCatalog.ScheduledJobManagement.List] } });
        ok.Should().BeTrue(body);

        var projectRole = await GetDbContext().Roles.SingleAsync(r => r.Name == "Retail Reader");
        projectRole.Scope.Should().Be(RoleScope.Project);

        (await SendAsync(root, HttpMethod.Post, "users/user", new { userName = "frank", name = "F", surname = "S", email = "frank@milvasoft.com", password = "Password1!", roleIdList = new[] { projectRole.Id } })).Ok.Should().BeFalse("project roles are not given to users directly");

        (await GetDbContext().ProjectMemberships.AnyAsync(m => m.UserId == carol.Id)).Should().BeFalse();
    }

    [Fact]
    public async Task MemberManager_CannotGiveMoreThanTheyHold_NorTouchAnotherProject()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var beta = await CreateProjectAsync(root, "Beta", "beta");

        var lead = await SeedProjectRoleAsync("Retail Lead", PermissionCatalog.ProjectMemberManagement.List, PermissionCatalog.ProjectMemberManagement.Update, PermissionCatalog.ScheduledJobManagement.List);
        var reader = await SeedProjectRoleAsync("Reader", PermissionCatalog.ScheduledJobManagement.List);
        var deleter = await SeedProjectRoleAsync("Deleter", PermissionCatalog.ScheduledJobManagement.List, PermissionCatalog.ScheduledJobManagement.Delete);

        var dave = await SeedUserAsync("dave");
        var carol = await SeedUserAsync("carol");

        await AddMembershipAsync(retail, dave.Id, lead);

        var daveInRetail = await LoginAsync("dave", "retail");

        (await SendAsync(daveInRetail, HttpMethod.Put, "projects/project/members", new { projectId = retail, userId = carol.Id, roleId = reader })).Ok.Should().BeTrue("dave holds every permission of Reader");

        (await SendRawAsync(daveInRetail, HttpMethod.Put, "projects/project/members", new { projectId = retail, userId = carol.Id, roleId = deleter })).StatusCode.Should().Be(HttpStatusCode.Forbidden, "dave does not hold ScheduledJobManagement.Delete");

        // Naming another project in the body while working in retail.
        (await SendRawAsync(daveInRetail, HttpMethod.Put, "projects/project/members", new { projectId = beta, userId = carol.Id, roleId = reader })).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendRawAsync(daveInRetail, HttpMethod.Get, $"projects/project/members?ProjectId={beta}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // And working in beta, where dave is no member.
        (await SendRawAsync(await LoginAsync("dave", "beta"), HttpMethod.Put, "projects/project/members", new { projectId = beta, userId = carol.Id, roleId = reader })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // In the Default project the project permissions of dave's membership do not apply.
        (await SendRawAsync(await LoginAsync("dave"), HttpMethod.Put, "projects/project/members", new { projectId = retail, userId = carol.Id, roleId = reader })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var memberships = await GetDbContext().ProjectMemberships.Where(m => m.UserId == carol.Id).ToListAsync();
        memberships.Should().ContainSingle(m => m.ProjectId == retail && m.RoleId == reader);

        var (_, members) = await SendAsync(daveInRetail, HttpMethod.Get, $"projects/project/members?ProjectId={retail}");
        members.Should().Contain("carol").And.Contain("dave");
    }

    [Fact]
    public async Task MembershipsFromSingleSignOn_CannotBeChangedInThePanel()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var reader = await SeedProjectRoleAsync("Reader", PermissionCatalog.ScheduledJobManagement.List);
        var carol = await SeedUserAsync("carol");

        var db = GetDbContext();
        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = retail, UserId = carol.Id, RoleId = reader, Source = ExternalProvider.Oidc, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();

        (await SendAsync(root, HttpMethod.Delete, $"projects/project/members?ProjectId={retail}&UserId={carol.Id}")).Ok.Should().BeFalse();

        (await GetDbContext().ProjectMemberships.AnyAsync(m => m.UserId == carol.Id)).Should().BeTrue();
    }

    [Fact]
    public async Task SingleSignOnMappings_GrantProjectMemberships_AndReplaceThemAtEverySignIn()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var beta = await CreateProjectAsync(root, "Beta", "beta");

        var editor = await SeedProjectRoleAsync("Project Editor", PermissionCatalog.ScheduledJobManagement.List, PermissionCatalog.ScheduledJobManagement.Update);
        var viewer = await SeedProjectRoleAsync("Project Viewer", PermissionCatalog.ScheduledJobManagement.List);

        var identities = _serviceProvider.GetRequiredService<IExternalIdentityService>();

        ExternalIdentityDescriptor SignIn(params ProjectGrant[] grants) => new()
        {
            Provider = ExternalProvider.Oidc,
            Issuer = "https://idp.example.com",
            RoleOwner = "https://idp.example.com",
            Subject = "sso-grace",
            UserName = "grace",
            Email = "grace@example.com",
            ProjectGrants = grants
        };

        await identities.ResolveAndBuildClaimsAsync(SignIn(new ProjectGrant("retail", "Project Editor"), new ProjectGrant("*", "Project Viewer"), new ProjectGrant("missing", "Project Editor"), new ProjectGrant("beta", "No Such Role")));

        var grace = await GetDbContext().Users.SingleAsync(u => u.UserName == "grace");
        var memberships = await GetDbContext().ProjectMemberships.Where(m => m.UserId == grace.Id).ToListAsync();

        memberships.Should().HaveCount(3, "retail as editor (the larger role wins), beta and Default as viewer; unknown projects and roles grant nothing");
        memberships.Should().Contain(m => m.ProjectId == retail && m.RoleId == editor && m.Source == ExternalProvider.Oidc);
        memberships.Should().Contain(m => m.ProjectId == beta && m.RoleId == viewer);

        // A local membership added in the panel is kept across sign-ins.
        var db = GetDbContext();
        await db.ProjectMemberships.Where(m => m.UserId == grace.Id && m.ProjectId == beta).ExecuteDeleteAsync();
        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = beta, UserId = grace.Id, RoleId = editor, Source = ExternalProvider.Local, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();

        // The group was left: the next sign-in takes the mapped memberships away.
        await identities.ResolveAndBuildClaimsAsync(SignIn());

        memberships = await GetDbContext().ProjectMemberships.Where(m => m.UserId == grace.Id).ToListAsync();
        memberships.Should().ContainSingle().Which.Should().Match<ProjectMembership>(m => m.ProjectId == beta && m.Source == ExternalProvider.Local);
    }

    #endregion

    #region Moving

    [Fact]
    public async Task MovingAJob_TakesItsHistory_AndOnlyTheTargetsMembersSeeIt()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker, withWorkflow: false);

        var reader = await SeedProjectRoleAsync("Reader", PermissionCatalog.ScheduledJobManagement.List, PermissionCatalog.FailedOccurrenceManagement.List);
        var carol = await SeedUserAsync("carol");
        await AddMembershipAsync(retail, carol.Id, reader);

        var (planned, plan) = await SendAsync(root, HttpMethod.Post, "projects/move/plan", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } });
        planned.Should().BeTrue();
        plan.Should().Contain("\"canMove\":true");

        (await GetDbContext().ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(1, "planning changes nothing");

        var (moved, result) = await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } });
        moved.Should().BeTrue(result);

        var db = GetDbContext();
        (await db.ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(retail);
        (await db.JobOccurrences.IgnoreQueryFilters().SingleAsync(o => o.Id == data.OccurrenceId)).ProjectId.Should().Be(retail);
        (await db.JobOccurrenceLogs.IgnoreQueryFilters().Where(l => l.OccurrenceId == data.OccurrenceId).Select(l => l.ProjectId).Distinct().ToListAsync()).Should().Equal(retail);
        (await db.FailedOccurrences.IgnoreQueryFilters().SingleAsync(f => f.OccurrenceId == data.OccurrenceId)).ProjectId.Should().Be(retail);

        var carolJobs = await (await SendRawAsync(await LoginAsync("carol", "retail"), new HttpMethod("PATCH"), "jobs", new { })).Content.ReadAsStringAsync();
        carolJobs.Should().Contain(_defaultMarker);

        var rootDefaultJobs = await (await SendRawAsync(await LoginAsync(GlobalConstant.RootUsername, "default"), new HttpMethod("PATCH"), "jobs", new { })).Content.ReadAsStringAsync();
        rootDefaultJobs.Should().NotContain(_defaultMarker, "the job left the Default project");
    }

    [Fact]
    public async Task MovingAJob_ThatAWorkflowStayingBehindUses_IsRefused_AndChangesNothing()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker);

        var (moved, body) = await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } });

        moved.Should().BeFalse();
        body.Should().Contain($"{_defaultMarker}-workflow");

        var db = GetDbContext();
        (await db.ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(1);
        (await db.JobOccurrences.IgnoreQueryFilters().SingleAsync(o => o.Id == data.OccurrenceId)).ProjectId.Should().Be(1);
    }

    [Fact]
    public async Task MovingAWorkflow_TakesItsJobsRunsAndTriggers()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker);

        var (moved, body) = await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, workflowIds = new[] { data.WorkflowId } });
        moved.Should().BeTrue(body);

        var db = GetDbContext();
        (await db.Workflows.IgnoreQueryFilters().SingleAsync(w => w.Id == data.WorkflowId)).ProjectId.Should().Be(retail);
        (await db.WorkflowRuns.IgnoreQueryFilters().SingleAsync(r => r.Id == data.RunId)).ProjectId.Should().Be(retail);
        (await db.ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(retail, "the workflow's job moves with it");
        (await db.JobOccurrences.IgnoreQueryFilters().SingleAsync(o => o.Id == data.OccurrenceId)).ProjectId.Should().Be(retail);
    }

    [Fact]
    public async Task MovingAJobThatUsesASecret_NeedsTheSecretInTheTarget_OrACopy()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker, withWorkflow: false);

        var cipher = _serviceProvider.GetRequiredService<ISecretCipher>();
        var (encrypted, keyId) = cipher.Encrypt("s3cr3t", ISecretCipher.ContextFor(1, "shop-token"));

        var db = GetDbContext();
        db.Secrets.Add(new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = 1, Name = "shop-token", EncryptedValue = encrypted, KeyId = keyId });
        await db.ScheduledJobs.IgnoreQueryFilters().Where(j => j.Id == data.JobId).ExecuteUpdateAsync(s => s.SetProperty(j => j.JobData, """{"auth":"Bearer {{secret:shop-token}}"}"""));
        await db.SaveChangesAsync();

        var (moved, body) = await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } });

        moved.Should().BeFalse();
        body.Should().Contain("shop-token");
        (await GetDbContext().ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(1);

        (moved, body) = await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId }, copyMissingDependencies = true });
        moved.Should().BeTrue(body);

        var secrets = await GetDbContext().Secrets.IgnoreQueryFilters().Where(s => s.Name == "shop-token").ToListAsync();
        secrets.Select(s => s.ProjectId).Should().BeEquivalentTo([1, retail], "the source keeps its own");

        var copy = secrets.Single(s => s.ProjectId == retail);
        cipher.Decrypt(copy.EncryptedValue, copy.KeyId, ISecretCipher.ContextFor(retail, "shop-token")).Should().Be("s3cr3t");
    }

    [Fact]
    public async Task OnlyMoversMove_AndArchivedProjectsTakeNothing()
    {
        var root = await LoginAsync(GlobalConstant.RootUsername);
        var retail = await CreateProjectAsync(root, "Retail", "retail");
        var data = await SeedDataAsync(ProjectDefaults.DefaultProjectId, _defaultMarker, withWorkflow: false);

        await SeedUserWithPermissionsAsync("erin", "defaultpass", PermissionCatalog.ProjectManagement.List, PermissionCatalog.ScheduledJobManagement.Update);

        (await SendRawAsync(await LoginAsync("erin"), HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } })).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await SendAsync(root, HttpMethod.Put, "projects/project/archive", new { id = retail })).Ok.Should().BeTrue();
        (await SendAsync(root, HttpMethod.Post, "projects/move", new { sourceProjectId = 1, targetProjectId = retail, jobIds = new[] { data.JobId } })).Ok.Should().BeFalse();

        (await GetDbContext().ScheduledJobs.IgnoreQueryFilters().SingleAsync(j => j.Id == data.JobId)).ProjectId.Should().Be(1);
    }

    #endregion

    #region Helpers

    private sealed record Seeded(Guid JobId, Guid OccurrenceId, Guid WorkflowId, Guid RunId);

    private async Task<int> CreateProjectAsync(HttpClient client, string name, string slug)
    {
        var (ok, body) = await SendAsync(client, HttpMethod.Post, "projects/project", new { name, slug, description = $"{name} team", color = "#3d45aa" });

        ok.Should().BeTrue(body);

        return JsonDocument.Parse(body).RootElement.GetProperty("data").GetInt32();
    }

    private async Task<Seeded> SeedDataAsync(int projectId, string marker, bool withWorkflow = true)
    {
        var db = GetDbContext();
        var now = DateTime.UtcNow;

        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            DisplayName = $"{marker}-job",
            JobNameInWorker = $"{marker}Job",
            WorkerId = "test-worker",
            JobData = "{}",
            ExecuteAt = now.AddDays(1),
            IsActive = false,
            CreationDate = now
        };

        Workflow workflow = null;
        WorkflowRun run = null;

        if (withWorkflow)
        {
            workflow = new Workflow
            {
                Id = Guid.CreateVersion7(),
                ProjectId = projectId,
                Name = $"{marker}-workflow",
                Definition = new() { Steps = [new() { Id = Guid.CreateVersion7(), Key = "a", JobId = job.Id, StepName = "A" }] },
                CreationDate = now
            };

            run = new WorkflowRun { Id = Guid.CreateVersion7(), ProjectId = projectId, WorkflowId = workflow.Id, CorrelationId = Guid.CreateVersion7(), Status = WorkflowStatus.Completed, CreatedAt = now };
        }

        var occurrence = new JobOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            JobDisplayName = job.DisplayName,
            CorrelationId = Guid.CreateVersion7(),
            WorkerId = "test-worker",
            Status = JobOccurrenceStatus.Failed,
            CreatedAt = now,
            WorkflowRunId = run?.Id
        };

        var log = new JobOccurrenceLog { Id = Guid.CreateVersion7(), ProjectId = projectId, OccurrenceId = occurrence.Id, Timestamp = now, Level = "Error", Message = $"{marker}-log" };

        var failed = new FailedOccurrence
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            JobId = job.Id,
            OccurrenceId = occurrence.Id,
            CorrelationId = occurrence.CorrelationId,
            JobDisplayName = job.DisplayName,
            JobNameInWorker = job.JobNameInWorker,
            WorkerId = "test-worker",
            JobData = "{}",
            Exception = $"{marker}-exception",
            FailedAt = now
        };

        var secret = new ProjectSecret { Id = Guid.CreateVersion7(), ProjectId = projectId, Name = $"{marker.ToLowerInvariant()}-secret", EncryptedValue = "v1.AAAA", KeyId = "0000000000000000" };

        db.Add(job);

        if (workflow is not null)
            db.AddRange(workflow, run);

        db.AddRange(occurrence, log, failed, secret);

        await db.SaveChangesAsync();

        return new Seeded(job.Id, occurrence.Id, workflow?.Id ?? Guid.Empty, run?.Id ?? Guid.Empty);
    }

    private async Task<Dictionary<string, int>> SeedPermissionsAsync(params string[] permissions)
    {
        var db = GetDbContext();
        var result = new Dictionary<string, int>();

        foreach (var permission in permissions.Distinct())
        {
            var (group, name) = (permission.Split('.')[0], permission.Split('.')[1]);

            var existing = await db.Permissions.FirstOrDefaultAsync(p => p.PermissionGroup == group && p.Name == name);

            if (existing is null)
            {
                existing = new Permission { Id = _nextPermissionId++, Name = name, NormalizedName = name.MilvaNormalize(), Description = permission, PermissionGroup = group, PermissionGroupDescription = group };
                db.Permissions.Add(existing);
                await db.SaveChangesAsync();
            }

            result[permission] = existing.Id;
        }

        return result;
    }

    private async Task<int> SeedProjectRoleAsync(string name, params string[] permissions)
    {
        var ids = await SeedPermissionsAsync(permissions);
        var db = GetDbContext();

        var role = new Role
        {
            Name = name,
            Scope = RoleScope.Project,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            RolePermissionRelations = [.. ids.Values.Select(id => new RolePermissionRelation { PermissionId = id })]
        };

        db.Roles.Add(role);
        await db.SaveChangesAsync();

        return role.Id;
    }

    private async Task<User> SeedUserAsync(string userName)
    {
        var db = GetDbContext();

        var user = new User
        {
            UserName = userName,
            NormalizedUserName = userName.ToUpperInvariant(),
            Email = $"{userName}@milvasoft.com",
            NormalizedEmail = $"{userName}@milvasoft.com".ToUpperInvariant(),
            Name = userName,
            Surname = "User",
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            EmailConfirmed = true
        };

        _serviceProvider.GetRequiredService<IMilvaUserManager<User, int>>().SetPasswordHash(user, "defaultpass");

        db.Users.Add(user);
        await db.SaveChangesAsync();

        return user;
    }

    private async Task AddMembershipAsync(int projectId, int userId, int roleId)
    {
        var db = GetDbContext();

        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = projectId, UserId = userId, RoleId = roleId, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }

    private async Task<HttpClient> LoginAsync(string userName, string projectSlug = null)
    {
        var client = await _factory.CreateClient().LoginAsync(userName);

        if (projectSlug is not null)
            client.DefaultRequestHeaders.Add(ProjectResolution.HeaderName, projectSlug);

        return client;
    }

    private static Task<HttpResponseMessage> SendRawAsync(HttpClient client, HttpMethod method, string path, object body = null)
    {
        var request = new HttpRequestMessage(method, $"{_baseUrl}/{path}");

        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        return client.SendAsync(request);
    }

    private static async Task<(bool Ok, string Body)> SendAsync(HttpClient client, HttpMethod method, string path, object body = null)
    {
        var response = await SendRawAsync(client, method, path, body);
        var text = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            return (false, text);

        using var document = JsonDocument.Parse(text);

        return (document.RootElement.EnumerateObject().First(p => p.NameEquals("isSuccess")).Value.GetBoolean(), text);
    }

    #endregion
}
