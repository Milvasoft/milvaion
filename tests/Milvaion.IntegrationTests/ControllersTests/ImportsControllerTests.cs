using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Application.Utils.Projects;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Helpers;
using Milvasoft.Identity.Abstract;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// Plan and apply of imports through the API, in a host with projects enabled: what is created, that re-importing does
/// not duplicate, that credentials stay out, and that an import in one project is invisible in another.
/// </summary>
[Collection(nameof(ProjectsTestCollection))]
[Trait("Controller Integration Tests", "Imports from other schedulers.")]
public class ImportsControllerTests(ProjectsWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/imports";
    private const string _betaSlug = "imports-beta";

    private static readonly string[] _fixtureSecrets = ["example-not-a-real-key-123", "example-header-key-456", "example-report-pass", "example-summary-token", "example-backup-password", "example-partner-pass"];

    private static readonly string[] _importerPermissions =
    [
        PermissionCatalog.ImportManagement.List,
        PermissionCatalog.ImportManagement.Plan,
        PermissionCatalog.ImportManagement.Apply,
        PermissionCatalog.ScheduledJobManagement.List,
        PermissionCatalog.ScheduledJobManagement.Create,
        PermissionCatalog.ScheduledJobManagement.Update,
        PermissionCatalog.WorkflowManagement.List,
        PermissionCatalog.WorkflowManagement.Create,
        PermissionCatalog.WorkflowManagement.Update,
        PermissionCatalog.WorkflowManagement.Trigger,
    ];

    private int _betaId;

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await SeedRootUserAndSuperAdminRoleAsync();

        var db = GetDbContext();
        var beta = new Project { Slug = _betaSlug, Name = "Imports beta", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };

        db.Projects.Add(beta);
        await db.SaveChangesAsync();

        _betaId = beta.Id;

        await RegisterWorkerAsync("http-worker-01", "HttpRequestSenderJob");
        await RegisterWorkerAsync("command-worker-01", "CommandExecutionJob");
    }

    private static List<object> Files(string source, Func<string, string> edit = null)
        => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "ImportFixtures", source)).OrderBy(f => f, StringComparer.Ordinal).Select(f => (object)new { name = Path.GetFileName(f), content = (edit ?? (c => c))(File.ReadAllText(f)) })];

    private static async Task<JsonObject> PostAsync(HttpClient client, string path, object body)
    {
        var response = await client.PostAsJsonAsync($"{_baseUrl}/{path}", body);
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        return JsonNode.Parse(text)!.AsObject();
    }

    private static JsonObject Data(JsonObject response)
    {
        response["isSuccess"]!.GetValue<bool>().Should().BeTrue(response.ToJsonString());

        return response["data"]!.AsObject();
    }

    [Fact]
    public async Task Plan_ShowsEveryItem_AndChangesNothing()
    {
        var client = await _factory.CreateClient().LoginAsync();

        var plan = Data(await PostAsync(client, "plan", new { source = "Crontab", files = Files("crontab") }));

        plan["items"]!.AsArray().Should().HaveCount(9);
        plan["summary"]!["converted"]!.GetValue<int>().Should().Be(2);
        plan["summary"]!["unsupported"]!.GetValue<int>().Should().Be(2);
        plan["workers"]!["http"]!.GetValue<string>().Should().Be("http-worker-01");
        plan.ToJsonString().Should().NotContainAny(_fixtureSecrets);

        var db = GetDbContext();
        (await db.ScheduledJobs.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.ImportedItems.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Apply_CreatesJobsAndWorkflows_WithSecretReferences_AndRecordsWhereTheyCameFrom()
    {
        var client = await _factory.CreateClient().LoginAsync();

        var report = Data(await PostAsync(client, "apply", new { source = "N8n", files = Files("n8n") }));

        report["items"]!.AsArray().Select(i => i!["result"]!.GetValue<string>()).Should().OnlyContain(r => r == "Created");
        // The webhook of order sync, and the one WhatsApp's trigger became.
        report["triggerTokens"]!.AsArray().Select(t => t!["trigger"]!.GetValue<string>()).Should().BeEquivalentTo(["orders-hook", "whatsapp-message-received"]);
        report["triggerTokens"]!.AsArray().Should().OnlyContain(t => t!["path"]!.GetValue<string>().StartsWith("/hooks/"));
        report["secrets"]!.AsArray().Select(s => s!["name"]!.GetValue<string>()).Should().Contain("n8n-shop-api");

        var db = GetDbContext();
        var workflows = await db.Workflows.AsNoTracking().ToListAsync();
        var jobs = await db.ScheduledJobs.AsNoTracking().ToListAsync();

        // Order sync, its loop body, Notify small order and WhatsApp reminder to Gmail.
        workflows.Should().HaveCount(4);
        workflows.Should().OnlyContain(w => w.ProjectId == ProjectDefaults.DefaultProjectId);

        var orderSync = workflows.Single(w => w.Name == "Order sync");
        orderSync.IsActive.Should().BeFalse("it needs attention");
        orderSync.CronExpression.Should().Be("0 30 6 * * *");
        orderSync.TimeZoneId.Should().Be("Europe/Istanbul");
        orderSync.Definition.Steps.Should().HaveCount(9);

        // Every Task step runs a job that exists, and the sub-workflow and loop point at the created workflows.
        var taskJobIds = workflows.SelectMany(w => w.Definition.Steps).Where(s => s.NodeType == WorkflowNodeType.Task).Select(s => s.JobId!.Value).ToList();
        taskJobIds.Should().OnlyContain(id => jobs.Any(j => j.Id == id));
        orderSync.Definition.Steps.Single(s => s.Key == "notify_small_order").Config["workflowId"]!.GetValue<string>().Should().Be(workflows.Single(w => w.Name == "Notify small order").Id.ToString());
        orderSync.Definition.Steps.Single(s => s.Key == "each_line").Config["workflowId"]!.GetValue<string>().Should().Be(workflows.Single(w => w.Name == "Order sync / Each line").Id.ToString());
        orderSync.Definition.Steps.Single(s => s.Key == "fetch_orders").PositionX.Should().Be(240);

        // Step jobs never run on their own.
        jobs.Should().OnlyContain(j => j.CompletedAt != null && j.CronExpression == null);
        jobs.Should().Contain(j => j.WorkerId == "http-worker-01" && j.RoutingPattern == "worker.http-worker-01");

        var fetch = jobs.Single(j => j.DisplayName == "Order sync / Fetch orders");
        fetch.JobData.Should().Contain("{{secret:n8n-shop-api}}").And.NotContainAny(_fixtureSecrets);

        (await db.WorkflowTriggers.AsNoTracking().Select(t => t.WorkflowId).ToListAsync()).Should().BeEquivalentTo([orderSync.Id, workflows.Single(w => w.Name == "WhatsApp reminder to Gmail").Id]);

        var records = await db.ImportedItems.AsNoTracking().ToListAsync();
        records.Should().Contain(r => r.Source == "n8n" && r.Kind == "Workflow" && r.OriginalId == "Wk1nOrderSync" && r.EntityId == orderSync.Id);
        records.Should().OnlyContain(r => r.ProjectId == ProjectDefaults.DefaultProjectId);

        Data2(await client.GetFromJsonAsync<JsonObject>($"{_baseUrl}/items?Source=n8n")).Should().HaveCount(records.Count);
    }

    [Fact]
    public async Task Reimport_OfTheSameFiles_DuplicatesNothing_AndAChangedFileUpdatesInPlace()
    {
        var client = await _factory.CreateClient().LoginAsync();

        Data(await PostAsync(client, "apply", new { source = "Crontab", files = Files("crontab") }));

        var db = GetDbContext();
        var jobsBefore = await db.ScheduledJobs.AsNoTracking().OrderBy(j => j.DisplayName).ToListAsync();

        jobsBefore.Should().HaveCount(7);
        jobsBefore.Count(j => j.IsActive).Should().Be(2);

        var plan = Data(await PostAsync(client, "plan", new { source = "Crontab", files = Files("crontab") }));
        plan["summary"]!["unchanged"]!.GetValue<int>().Should().Be(7);

        var again = Data(await PostAsync(client, "apply", new { source = "Crontab", files = Files("crontab") }));
        again["items"]!.AsArray().Where(i => i!["entityId"] != null).Select(i => i!["result"]!.GetValue<string>()).Should().OnlyContain(r => r == "Unchanged");

        (await GetDbContext().ScheduledJobs.AsNoTracking().CountAsync()).Should().Be(7);

        var changed = Files("crontab", c => c.Replace("*/5 * * * *", "*/10 * * * *"));
        var update = Data(await PostAsync(client, "apply", new { source = "Crontab", files = changed }));

        update["summary"]!["updates"]!.GetValue<int>().Should().Be(1);

        var jobsAfter = await GetDbContext().ScheduledJobs.AsNoTracking().OrderBy(j => j.DisplayName).ToListAsync();

        jobsAfter.Select(j => j.Id).Should().BeEquivalentTo(jobsBefore.Select(j => j.Id));
        jobsAfter.Single(j => j.CronExpression == "0 */10 * * * *").Id.Should().Be(jobsBefore.Single(j => j.CronExpression == "0 */5 * * * *").Id);
    }

    [Fact]
    public async Task Reimport_OfAChangedWorkflow_KeepsItsIdAndStepsAndAddsAVersion()
    {
        var client = await _factory.CreateClient().LoginAsync();

        Data(await PostAsync(client, "apply", new { source = "N8n", files = Files("n8n") }));

        var before = await GetDbContext().Workflows.AsNoTracking().SingleAsync(w => w.Name == "Order sync");
        var report = Data(await PostAsync(client, "apply", new { source = "N8n", files = Files("n8n", c => c.Replace("https://shop.example.com/api/orders", "https://shop.example.com/api/v2/orders")) }));

        report["summary"]!["updates"]!.GetValue<int>().Should().Be(1);

        var db = GetDbContext();
        var after = await db.Workflows.AsNoTracking().SingleAsync(w => w.Name == "Order sync");
        var fetch = await db.ScheduledJobs.AsNoTracking().SingleAsync(j => j.DisplayName == "Order sync / Fetch orders");

        after.Id.Should().Be(before.Id);
        after.Definition.Steps.Select(s => s.Id).Should().BeEquivalentTo(before.Definition.Steps.Select(s => s.Id), "steps keep their ids, and their run history");
        fetch.JobData.Should().Contain("/api/v2/orders");
        fetch.Version.Should().Be(2);
        (await db.Workflows.AsNoTracking().CountAsync()).Should().Be(4);
        (await db.WorkflowTriggers.AsNoTracking().CountAsync()).Should().Be(2, "the webhook triggers are not created twice");
    }

    [Fact]
    public async Task Reimport_LeavesAJobChangedInMilvaionAlone()
    {
        var client = await _factory.CreateClient().LoginAsync();

        Data(await PostAsync(client, "apply", new { source = "Crontab", files = Files("crontab") }));

        var db = GetDbContext();
        var ping = await db.ScheduledJobs.AsNoTracking().SingleAsync(j => j.CronExpression == "0 */5 * * * *");

        // An edit in the dashboard raises the version.
        await db.ScheduledJobs.Where(j => j.Id == ping.Id)
                              .ExecuteUpdateAsync(s => s.SetProperty(j => j.Version, j => j.Version + 1)
                                                        .SetProperty(j => j.JobData, """{"url":"https://changed.example.com","method":"GET"}"""));

        var changed = Files("crontab", c => c.Replace("*/5 * * * *", "*/10 * * * *"));
        var report = Data(await PostAsync(client, "apply", new { source = "Crontab", files = changed }));

        report["items"]!.AsArray().Should().Contain(i => i!["result"]!.GetValue<string>() == "Changed in Milvaion, left as it is");
        (await GetDbContext().ScheduledJobs.AsNoTracking().SingleAsync(j => j.Id == ping.Id)).JobData.Should().Contain("changed.example.com");
    }

    [Fact]
    public async Task Apply_OfSelectedKeys_CreatesOnlyThem_AndTheWorkflowsTheyRun()
    {
        var client = await _factory.CreateClient().LoginAsync();

        var report = Data(await PostAsync(client, "apply", new { source = "N8n", files = Files("n8n"), keys = new[] { "workflow:Wk1nOrderSync" } }));

        // The sub-workflow it runs comes along.
        report["items"]!.AsArray().Select(i => i!["key"]!.GetValue<string>()).Should().BeEquivalentTo(["workflow:Wk2nNotify01", "workflow:Wk1nOrderSync"]);
    }

    [Fact]
    public async Task Apply_OfHangfire_CreatesDisabledJobsOnTheTargetWorker_AndTheStubsDownload()
    {
        var client = await _factory.CreateClient().LoginAsync();

        Data(await PostAsync(client, "apply", new { source = "Hangfire", files = Files("hangfire"), options = new { targetWorkerId = "billing-port" } }));

        var jobs = await GetDbContext().ScheduledJobs.AsNoTracking().ToListAsync();

        jobs.Should().HaveCount(3).And.OnlyContain(j => !j.IsActive && j.WorkerId == "billing-port");
        jobs.Single(j => j.DisplayName == "daily-invoices").TimeZoneId.Should().Be("Europe/Istanbul");
        jobs.Single(j => j.DisplayName == "partner-sync").JobData.Should().NotContain("example-partner-pass");

        var files = Data(await PostAsync(client, "files", new { source = "Hangfire", files = Files("hangfire") }));

        files["files"]!.AsArray().Select(f => f!.GetValue<string>()).Should().Contain(["stubs/InvoiceJobSendDailyInvoicesJob.cs", "stubs/README.md"]);
        Convert.FromBase64String(files["content"]!.GetValue<string>()).Should().NotBeEmpty();
    }

    [Fact]
    public async Task ImportInAProject_IsInvisibleInAnother()
    {
        await SeedImporterInBetaAsync("ivy");

        var ivy = await LoginInProjectAsync("ivy", _betaSlug);
        var root = await _factory.CreateClient().LoginAsync();

        Data(await PostAsync(ivy, "apply", new { source = "Crontab", files = Files("crontab") }));

        var db = GetDbContext();

        (await db.ScheduledJobs.IgnoreQueryFilters().AsNoTracking().Where(j => j.ProjectId == _betaId).CountAsync()).Should().Be(7);
        (await db.ScheduledJobs.IgnoreQueryFilters().AsNoTracking().Where(j => j.ProjectId != _betaId).CountAsync()).Should().Be(0);
        (await db.ImportedItems.IgnoreQueryFilters().AsNoTracking().Where(i => i.ProjectId == _betaId).CountAsync()).Should().Be(7);

        // The Default project neither lists them nor counts them as imported: its plan would create everything again.
        var defaultItems = Data2(await root.GetFromJsonAsync<JsonObject>($"{_baseUrl}/items"));
        defaultItems.Should().BeEmpty();

        var defaultPlan = Data(await PostAsync(root, "plan", new { source = "Crontab", files = Files("crontab") }));
        defaultPlan["items"]!.AsArray().Where(i => i!["status"]!.GetValue<string>() != "Unsupported").Should().OnlyContain(i => i!["action"]!.GetValue<string>() == "Create");

        var betaItems = Data2(await ivy.GetFromJsonAsync<JsonObject>($"{_baseUrl}/items"));
        betaItems.Should().HaveCount(7);

        var defaultJobs = await root.PatchAsJsonAsync($"{GlobalConstant.RoutePrefix}/v1.0/jobs", new { pageNumber = 1, rowCount = 100 });
        (await defaultJobs.Content.ReadAsStringAsync()).Should().NotContain("status.example.com");
    }

    [Fact]
    public async Task Apply_WithoutThePermissionToCreateJobs_IsRefused()
    {
        await SeedUserWithPermissionsAsync("ian", "defaultpass", PermissionCatalog.ImportManagement.Plan, PermissionCatalog.ImportManagement.Apply);

        var ian = await _factory.CreateClient().LoginAsync("ian");
        var response = await PostAsync(ian, "apply", new { source = "Crontab", files = Files("crontab") });

        response["isSuccess"]!.GetValue<bool>().Should().BeFalse();
        response.ToJsonString().Should().Contain("ScheduledJobManagement.Create");
        (await GetDbContext().ScheduledJobs.IgnoreQueryFilters().CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Plan_WithoutThePlanPermission_IsForbidden()
    {
        await SeedUserWithPermissionsAsync("ina", "defaultpass", PermissionCatalog.ImportManagement.List);

        var ina = await _factory.CreateClient().LoginAsync("ina");
        var response = await ina.PostAsJsonAsync($"{_baseUrl}/plan", new { source = "Crontab", files = Files("crontab") });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Plan_OfAFileThatIsNotTheSource_SaysWhy()
    {
        var client = await _factory.CreateClient().LoginAsync();

        var response = await PostAsync(client, "plan", new { source = "N8n", files = new[] { new { name = "x.json", content = "{\"secret\":\"do-not-echo\"}" } } });

        response["isSuccess"]!.GetValue<bool>().Should().BeFalse();
        response.ToJsonString().Should().Contain("x.json").And.NotContain("do-not-echo");
    }

    private static JsonArray Data2(JsonObject response) => response!["data"]!.AsArray();

    private async Task RegisterWorkerAsync(string workerId, string jobType)
    {
        var store = _serviceProvider.GetRequiredService<IWorkerStore>();

        await store.RegisterWorkerAsync(new WorkerDiscoveryRequest
        {
            WorkerId = workerId,
            InstanceId = $"{workerId}-instance",
            DisplayName = workerId,
            HostName = "test-host",
            IpAddress = "127.0.0.1",
            JobTypes = [jobType],
            RoutingPatterns = new Dictionary<string, string> { [jobType] = $"worker.{workerId}" },
            MaxParallelJobs = 4,
            Version = "2.0.0",
            Metadata = "{}"
        });
    }

    private async Task<HttpClient> LoginInProjectAsync(string userName, string projectSlug)
    {
        var client = await _factory.CreateClient().LoginAsync(userName);

        client.DefaultRequestHeaders.Add(ProjectResolution.HeaderName, projectSlug);

        return client;
    }

    /// <summary>
    /// A member of beta whose project role can import, and nothing in the Default project.
    /// </summary>
    private async Task SeedImporterInBetaAsync(string userName)
    {
        var db = GetDbContext();

        var permissions = _importerPermissions.Select((permission, index) => new Permission
        {
            Id = 700 + index,
            Name = permission.Split('.')[1],
            NormalizedName = permission.Split('.')[1].MilvaNormalize(),
            Description = permission,
            PermissionGroup = permission.Split('.')[0],
            PermissionGroupDescription = permission
        }).ToList();

        db.Permissions.AddRange(permissions);

        var role = new Role
        {
            Name = "Beta Importer",
            Scope = RoleScope.Project,
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            RolePermissionRelations = [.. permissions.Select(p => new RolePermissionRelation { PermissionId = p.Id })]
        };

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

        db.Roles.Add(role);
        db.Users.Add(user);
        await db.SaveChangesAsync();

        db.ProjectMemberships.Add(new ProjectMembership { ProjectId = _betaId, UserId = user.Id, RoleId = role.Id, CreationDate = DateTime.UtcNow });
        await db.SaveChangesAsync();
    }
}
