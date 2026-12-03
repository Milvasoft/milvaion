using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Domain;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Core.Helpers;
using Milvasoft.Identity.Abstract;
using System.Net;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The MCP servers an Agent step may call, as the step's settings offer them.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for controllers.")]
public class WorkflowAgentSettingsTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _url = "/api/v1/workflows/agents/mcp-servers";

    [Fact]
    public async Task AllowedMcpServers_ShouldNeedThePermissionToEditWorkflows()
    {
        await InitializeAsync();
        await SeedRootUserAndSuperAdminRoleAsync();
        await SeedUserAsync("reader", 600, PermissionCatalog.WorkflowManagement.List, PermissionCatalog.WorkflowManagement.Detail, PermissionCatalog.WorkflowManagement.Trigger);
        await SeedUserAsync("editor", 610, PermissionCatalog.WorkflowManagement.Update);

        var reader = await _factory.CreateClient().LoginAsync("reader");
        var editor = await _factory.CreateClient().LoginAsync("editor");

        (await reader.GetAsync(_url)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var response = await editor.GetAsync(_url);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        body.GetProperty("isSuccess").GetBoolean().Should().BeTrue();
        body.GetProperty("data").ValueKind.Should().Be(JsonValueKind.Array, "an installation without the setting allows no server");
    }

    private async Task SeedUserAsync(string userName, int firstPermissionId, params string[] permissions)
    {
        var db = GetDbContext();
        var existing = await db.Permissions.AsNoTracking().ToListAsync();
        var known = existing.Where(p => permissions.Contains($"{p.PermissionGroup}.{p.Name}")).ToList();
        var added = permissions.Where(permission => !known.Exists(p => $"{p.PermissionGroup}.{p.Name}" == permission)).Select((permission, index) => new Permission
        {
            Id = firstPermissionId + index,
            Name = permission.Split('.')[1],
            NormalizedName = permission.Split('.')[1].MilvaNormalize(),
            Description = permission,
            PermissionGroup = permission.Split('.')[0],
            PermissionGroupDescription = permission
        }).ToList();

        var role = new Role
        {
            Name = $"{userName}Role",
            CreationDate = DateTime.UtcNow,
            CreatorUserName = GlobalConstant.SystemUsername,
            RolePermissionRelations = [.. known.Concat(added).Select(p => new RolePermissionRelation { PermissionId = p.Id })]
        };

        db.Permissions.AddRange(added);
        db.Roles.Add(role);
        await db.SaveChangesAsync();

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
            EmailConfirmed = true,
            RoleRelations = [new() { RoleId = role.Id }]
        };

        _serviceProvider.GetRequiredService<IMilvaUserManager<User, int>>().SetPasswordHash(user, "defaultpass");

        db.Users.Add(user);
        await db.SaveChangesAsync();
    }
}
