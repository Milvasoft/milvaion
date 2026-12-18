using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Fulow.Api.Mcp;
using Fulow.Api.Services;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Utils.PermissionManager;
using ModelContextProtocol.Server;
using Moq;
using System.Reflection;
using System.Security.Claims;
using System.Text.Json;

namespace Fulow.UnitTests.InfrastructureTests.Ai;

[Trait("Infrastructure Unit Tests", "Assistant: which tools need a confirmation, and their arguments.")]
public class AssistantToolsTests
{
    private static AssistantTools NewTools(params string[] permissions)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "ada"), .. permissions.Select(p => new Claim(ClaimTypes.Role, p))], "test"));

        var services = new ServiceCollection().AddSingleton<IHttpContextAccessor>(new HttpContextAccessor { HttpContext = new DefaultHttpContext { User = user } })
                                              .AddScoped<McpPermissionGuard>()
                                              .AddSingleton(Mock.Of<MediatR.IMediator>())
                                              .BuildServiceProvider();

        var serverTools = typeof(FulowJobTools).Assembly.GetTypes()
                                                  .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
                                                  .SelectMany(t => t.GetMethods().Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null))
                                                  .Select(m => McpServerTool.Create(m, _ => null));

        var workflowTools = new Fulow.Application.Features.Ai.WorkflowTools.WorkflowToolCatalog(Mock.Of<Fulow.Application.Interfaces.IFulowDbContextAccessor>(), Mock.Of<MediatR.IMediator>(), services.GetRequiredService<IHttpContextAccessor>(), null);

        return new AssistantTools(serverTools, services, workflowTools, NullLogger<AssistantTools>.Instance);
    }

    /// <summary>
    /// The list is written out on purpose: a new tool that changes something must not become read-only by a slip, and one that
    /// is marked read-only must be looked at here first.
    /// </summary>
    [Fact]
    public void ReadOnlyTools_ShouldBeExactlyThese()
        => NewTools().Tools.Where(t => t.IsReadOnly).Select(t => t.Name).Should().BeEquivalentTo(
        [
            "get_configuration", "get_database_statistics", "get_exclusion_calendar", "get_failure", "get_job", "get_job_statistics", "get_latest_report", "get_occurrence", "get_overview",
            "get_queue_info", "get_queue_stats", "get_report", "get_resource_usage", "get_settings", "get_system_health", "get_worker", "get_workflow", "get_workflow_run", "list_activity_logs",
            "list_exclusion_calendars", "list_failures", "list_jobs", "list_notifications", "list_occurrences", "list_permissions", "list_reports", "list_tags", "list_workers", "list_workflow_runs",
            "list_workflows", "search_logs", "summarize_logs", "summarize_failures", "list_projects", "get_current_project", "plan_import",
            "list_apps", "get_app", "validate_workflow",
            "list_kv_entries", "get_kv_entry", "get_git_sync_status", "plan_git_pull",
            "list_limits", "get_limit_usage", "list_triggers",
            // Personal memories change only what this user's assistant knows; the project's need a confirmation.
            "docs_search", "read_guide", "memory_search", "remember", "forget"
        ]);

    [Fact]
    public void EveryTool_ShouldBeOffered()
        => NewTools().Tools.Select(t => t.Name).Should().Contain(["create_job", "update_job", "delete_job", "trigger_job", "create_workflow", "update_workflow", "cancel_occurrence"]).And.OnlyHaveUniqueItems();

    [Fact]
    public async Task Invoke_ShouldRunAsTheCaller()
    {
        var refused = await NewTools().InvokeAsync("list_tags", "{}");

        refused.IsError.Should().BeTrue();
        refused.Content.Should().Contain(PermissionCatalog.ScheduledJobManagement.List);
    }

    [Theory]
    [InlineData("no_such_tool", "{}")]
    [InlineData("get_job", "{}")]
    [InlineData("get_job", """{"jobId":"not-a-guid"}""")]
    public async Task Invoke_ShouldAnswerWithAnError(string name, string arguments) => (await NewTools(PermissionCatalog.App.SuperAdmin).InvokeAsync(name, arguments)).IsError.Should().BeTrue();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[1]")]
    [InlineData("\"x\"")]
    [InlineData("""{"a":1,"a":2}""")]
    [InlineData("""{"a":{"b":1,"b":2}}""")]
    [InlineData("""{"a":""")]
    [InlineData("""{"a":1} trailing""")]
    public void Normalize_ShouldRefuseWhatIsNotOneObject(string arguments) => AssistantToolArguments.Normalize(arguments).Should().BeNull();

    [Fact]
    public void Normalize_ShouldKeepTheValues()
        => JsonDocument.Parse(AssistantToolArguments.Normalize("""{"name":"Şirket","n":1.50,"list":[1,{"x":null}]}""")).RootElement.GetRawText().Should().Contain("Şirket").And.Contain("1.50");

    [Fact]
    public void Hash_ShouldBindEverything()
    {
        var conversation = Guid.NewGuid();
        var hash = AssistantToolArguments.Hash("t", "{}", conversation, 1, 1);

        AssistantToolArguments.Hash("t", "{}", conversation, 1, 1).Should().Be(hash);

        new[]
        {
            AssistantToolArguments.Hash("u", "{}", conversation, 1, 1),
            AssistantToolArguments.Hash("t", "{ }", conversation, 1, 1),
            AssistantToolArguments.Hash("t", "{}", Guid.NewGuid(), 1, 1),
            AssistantToolArguments.Hash("t", "{}", conversation, 2, 1),
            AssistantToolArguments.Hash("t", "{}", conversation, 1, 2)
        }.Should().NotContain(hash).And.OnlyHaveUniqueItems();
    }
}
