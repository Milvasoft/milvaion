using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Application.Utils.PermissionManager;
using Milvaion.Infrastructure.Services.Approvals;
using Milvaion.IntegrationTests.TestBase;
using System.Net;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The endpoints of approval links, and the service behind them with the real role check. The engine's store is replaced by
/// one in memory; the service is built from the running host, because a second host is not reliable in this suite.
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for ApprovalLinksController.")]
public class ApprovalLinksControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/approvallinks";

    /// <summary>The role of a seeded user is named after the user.</summary>
    private sealed class InMemoryStore : IApprovalRecordStore
    {
        private readonly HashSet<Guid> _used = [];

        public Guid ApprovalId { get; } = Guid.NewGuid();
        public List<ApprovalDecision> Decisions { get; } = [];

        public Task<ApprovalRecord> FindAsync(Guid approvalId, Guid tokenId, CancellationToken cancellationToken = default)
            => Task.FromResult(approvalId != ApprovalId ? null : new ApprovalRecord
            {
                Title = "Deploy",
                IsPending = true,
                TokenUsed = _used.Contains(tokenId),
                ApproverRoles = ["approverRole"]
            });

        public Task<bool> TryRespondAsync(ApprovalDecision decision, CancellationToken cancellationToken = default)
        {
            if (!_used.Add(decision.TokenId))
                return Task.FromResult(false);

            Decisions.Add(decision);

            return Task.FromResult(true);
        }
    }

    private readonly InMemoryStore _store = new();

    [Theory]
    [InlineData("view")]
    [InlineData("open")]
    [InlineData("respond")]
    [InlineData("respond/link")]
    public async Task Get_ShouldNeverReachTheApproval(string path)
    {
        var response = await _factory.CreateClient().GetAsync($"{_baseUrl}/{path}?token=x&approved=true");

        // Refused, or answered with the dashboard page by the SPA fallback; never by the endpoint.
        (await response.Content.ReadAsStringAsync()).Should().NotContain("isSuccess");
    }

    [Theory]
    [InlineData("open")]
    [InlineData("respond")]
    public async Task UserEndpoints_SignedOut_ShouldBeUnauthorized(string path)
        => (await _factory.CreateClient().PostAsJsonAsync($"{_baseUrl}/{path}", new { token = "x.y", approved = true })).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

    [Theory]
    [InlineData("view")]
    [InlineData("respond/link")]
    public async Task InvalidToken_SignedOut_ShouldBeRefused(string path)
        => (await PostAsync(_factory.CreateClient(), path)).Should().Contain("\"isSuccess\":false");

    [Theory]
    [InlineData("open")]
    [InlineData("respond")]
    public async Task InvalidToken_SignedIn_ShouldBeRefused(string path)
    {
        await SeedUserWithPermissionsAsync("approver");
        var client = await _factory.CreateClient().LoginAsync("approver");

        (await PostAsync(client, path)).Should().Contain("\"isSuccess\":false");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserWithTheRole_ShouldAnswerOnceAfterItWasOpenedSignedOut(bool approved)
    {
        var user = await SeedUserWithPermissionsAsync("approver");
        var service = CreateService();
        var token = CreateToken(service);

        (await service.ViewAsync(token)).SignInRequired.Should().BeTrue();
        (await service.RespondAsUserAsync(token, user.Id, user.UserName, Answer(approved))).Should().Be(ApprovalLinkOutcome.Accepted);
        (await service.RespondAsUserAsync(token, user.Id, user.UserName, Answer(approved))).Should().Be(ApprovalLinkOutcome.Unusable);

        var decision = _store.Decisions.Should().ContainSingle().Subject;
        decision.RespondedBy.Should().Be(ApprovalResponderKind.User);
        decision.UserId.Should().Be(user.Id);
        decision.Approved.Should().Be(approved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UserWithoutTheRole_ShouldBeRefused(bool approved)
    {
        var user = await SeedUserWithPermissionsAsync("somebody", permissions: PermissionCatalog.WorkflowManagement.Update);

        await ShouldBeRefusedAsync(user.Id, approved);
    }

    [Fact]
    public async Task SuperAdminWithoutTheRole_ShouldBeRefused()
    {
        var root = await SeedRootUserAndSuperAdminRoleAsync();

        await ShouldBeRefusedAsync(root.Id, approved: true);
    }

    [Fact]
    public async Task LockedUserWithTheRole_ShouldBeRefused()
    {
        var user = await SeedUserWithPermissionsAsync("approver");
        var lockoutEnd = DateTimeOffset.UtcNow.AddHours(1);

        await GetDbContext().Users.Where(u => u.Id == user.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, lockoutEnd));

        await ShouldBeRefusedAsync(user.Id, approved: true);
    }

    [Fact]
    public async Task RoleTakenAway_ShouldBeRefused()
    {
        var user = await SeedUserWithPermissionsAsync("approver");

        await GetDbContext().UserRoleRelations.Where(r => r.UserId == user.Id).ExecuteDeleteAsync();

        await ShouldBeRefusedAsync(user.Id, approved: true);
    }

    private async Task ShouldBeRefusedAsync(int userId, bool approved)
    {
        var service = CreateService();
        var token = CreateToken(service);

        (await service.OpenAsync(token, userId)).Should().Be((ApprovalLinkOutcome.NotAllowed, (ApprovalLinkView)null));
        (await service.RespondAsUserAsync(token, userId, "name", Answer(approved))).Should().Be(ApprovalLinkOutcome.NotAllowed);

        _store.Decisions.Should().BeEmpty();

        // Refusing it did not use it up.
        (await service.ViewAsync(token)).Should().NotBeNull();
    }

    private ApprovalLinkService CreateService()
        => ActivatorUtilities.CreateInstance<ApprovalLinkService>(_serviceProvider, _store, Options.Create(new AlertingOptions { MilvaionAppUrl = "https://milvaion.example.com" }));

    private string CreateToken(ApprovalLinkService service) => service.CreateUrl(_store.ApprovalId, "Ops mail", "jane@example.com", DateTime.UtcNow.AddHours(1)).Split('#')[1];

    private static ApprovalAnswer Answer(bool approved) => new(approved, "comment", "10.0.0.1");

    private static async Task<string> PostAsync(HttpClient client, string path)
        => await (await client.PostAsJsonAsync($"{_baseUrl}/{path}", new { token = "x.y", approved = true })).Content.ReadAsStringAsync();
}
