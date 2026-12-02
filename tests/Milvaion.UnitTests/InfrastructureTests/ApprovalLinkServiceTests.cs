using FluentAssertions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Services.Approvals;
using Moq;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "Approval links: signature, expiry and single use.")]
public class ApprovalLinkServiceTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Keeps one approval in memory, the way the engine keeps it in the database.</summary>
    private sealed class InMemoryStore : IApprovalRecordStore
    {
        public Guid ApprovalId { get; } = Guid.NewGuid();
        public bool IsPending { get; set; } = true;
        public bool RequiresForm { get; set; }
        public bool AllowWithoutSignIn { get; set; }
        public DateTime? ExpiresAt { get; set; }
        public HashSet<Guid> UsedTokens { get; } = [];
        public List<ApprovalDecision> Decisions { get; } = [];

        public Task<ApprovalRecord> FindAsync(Guid approvalId, Guid tokenId, CancellationToken cancellationToken = default)
            => Task.FromResult(approvalId != ApprovalId ? null : new ApprovalRecord
            {
                Title = "Deploy",
                Message = "Go?",
                IsPending = IsPending,
                ExpiresAt = ExpiresAt,
                TokenUsed = UsedTokens.Contains(tokenId),
                RequiresForm = RequiresForm,
                ProjectId = 7,
                ApproverRoles = ["Release managers"],
                AllowWithoutSignIn = AllowWithoutSignIn
            });

        public Task<bool> TryRespondAsync(ApprovalDecision decision, CancellationToken cancellationToken = default)
        {
            if (!IsPending || !UsedTokens.Add(decision.TokenId))
                return Task.FromResult(false);

            Decisions.Add(decision);

            return Task.FromResult(true);
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private const int _approver = 1;
    private const int _otherUser = 2;

    private static readonly ApprovalAnswer _approve = new(true, "ok", "10.0.0.1");
    private static readonly ApprovalAnswer _reject = new(false, null, null);

    private static ApprovalLinkService Service(InMemoryStore store, DateTimeOffset? now = null, string secret = "unit-test-secret", string appUrl = "https://milvaion.example.com/base")
    {
        var roles = new Mock<IApproverRoleChecker>();
        roles.Setup(r => r.HoldsAnyAsync(_approver, It.Is<IReadOnlyCollection<string>>(n => n.Contains("Release managers")), 7, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        return new ApprovalLinkService(new MilvaionConfig { ApiKey = new ApiKeyOptions { Secret = secret } },
                                       Options.Create(new AlertingOptions { MilvaionAppUrl = appUrl }),
                                       store,
                                       roles.Object,
                                       new FixedTime(now ?? _now));
    }

    private static string Token(InMemoryStore store, string secret = "unit-test-secret", Guid? approvalId = null)
        => Service(store, secret: secret).CreateUrl(approvalId ?? store.ApprovalId, "Ops mail", "jane@example.com", _now.AddHours(1).UtcDateTime).Split('#')[1];

    [Fact]
    public void CreateUrl_ShouldPutTheTokenInTheFragment()
    {
        var store = new InMemoryStore();

        Service(store).CreateUrl(store.ApprovalId, "Ops mail", "jane@example.com", _now.AddHours(1).UtcDateTime).Should().StartWith("https://milvaion.example.com/base/approvals/link#");
        Service(store, appUrl: "").CreateUrl(store.ApprovalId, "Ops mail", "jane@example.com", _now.AddHours(1).UtcDateTime).Should().BeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignInMode_WithTheRole_ShouldRecordTheUserOnce(bool approved)
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var service = Service(store);
        var answer = new ApprovalAnswer(approved, "ok", "10.0.0.1");

        (await service.OpenAsync(token, _approver)).View.Title.Should().Be("Deploy");
        (await service.RespondAsUserAsync(token, _approver, "jane", answer)).Should().Be(ApprovalLinkOutcome.Accepted);
        (await service.RespondAsUserAsync(token, _approver, "jane", answer)).Should().Be(ApprovalLinkOutcome.Unusable);

        var decision = store.Decisions.Should().ContainSingle().Subject;
        decision.Should().BeEquivalentTo(new ApprovalDecision
        {
            ApprovalId = store.ApprovalId,
            TokenId = store.UsedTokens.Single(),
            RespondedBy = ApprovalResponderKind.User,
            UserId = _approver,
            UserName = "jane",
            Approved = approved,
            Comment = "ok",
            IpAddress = "10.0.0.1"
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignInMode_WithoutTheRole_ShouldBeRefusedWithoutUsingUpTheLink(bool approved)
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var service = Service(store);

        var (outcome, view) = await service.OpenAsync(token, _otherUser);

        outcome.Should().Be(ApprovalLinkOutcome.NotAllowed);
        view.Should().BeNull();
        (await service.RespondAsUserAsync(token, _otherUser, "joe", new ApprovalAnswer(approved, null, null))).Should().Be(ApprovalLinkOutcome.NotAllowed);
        store.UsedTokens.Should().BeEmpty();

        (await service.RespondAsUserAsync(token, _approver, "jane", _approve)).Should().Be(ApprovalLinkOutcome.Accepted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignInMode_SignedOut_ShouldShowNothingAndUseUpNothing(bool approved)
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var service = Service(store);

        (await service.ViewAsync(token)).Should().Be(new ApprovalLinkView { SignInRequired = true });
        (await service.RespondAsLinkAsync(token, new ApprovalAnswer(approved, null, null))).Should().Be(ApprovalLinkOutcome.SignInRequired);
        store.UsedTokens.Should().BeEmpty();

        (await service.RespondAsUserAsync(token, _approver, "jane", _approve)).Should().Be(ApprovalLinkOutcome.Accepted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LinkMode_ShouldRecordTheChannelAndAddressOnce(bool approved)
    {
        var store = new InMemoryStore { AllowWithoutSignIn = true };
        var token = Token(store);
        var service = Service(store);
        var answer = new ApprovalAnswer(approved, "ok", "10.0.0.1");

        (await service.ViewAsync(token)).Title.Should().Be("Deploy");
        (await service.RespondAsLinkAsync(token, answer)).Should().Be(ApprovalLinkOutcome.Accepted);
        (await service.RespondAsLinkAsync(token, answer)).Should().Be(ApprovalLinkOutcome.Unusable);

        store.Decisions.Should().ContainSingle().Which.Should().BeEquivalentTo(new ApprovalDecision
        {
            ApprovalId = store.ApprovalId,
            TokenId = store.UsedTokens.Single(),
            RespondedBy = ApprovalResponderKind.Link,
            Channel = "Ops mail",
            Address = "jane@example.com",
            Approved = approved,
            Comment = "ok",
            IpAddress = "10.0.0.1"
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Opening_ShouldNeverAnswerOrUseUpTheLink(bool allowWithoutSignIn)
    {
        var store = new InMemoryStore { AllowWithoutSignIn = allowWithoutSignIn };
        var token = Token(store);

        for (var i = 0; i < 3; i++)
        {
            (await Service(store).ViewAsync(token)).Should().NotBeNull();
            await Service(store).OpenAsync(token, _approver);
        }

        store.Decisions.Should().BeEmpty();
        store.UsedTokens.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredLink_ShouldBeRefused(bool allowWithoutSignIn)
    {
        var store = new InMemoryStore { AllowWithoutSignIn = allowWithoutSignIn };

        await ShouldBeUnusableAsync(Service(store, _now.AddHours(2)), Token(store));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredOrAnsweredApproval_ShouldBeRefused(bool allowWithoutSignIn)
    {
        var expired = new InMemoryStore { ExpiresAt = _now.UtcDateTime, AllowWithoutSignIn = allowWithoutSignIn };
        var answered = new InMemoryStore { IsPending = false, AllowWithoutSignIn = allowWithoutSignIn };

        await ShouldBeUnusableAsync(Service(expired), Token(expired));
        await ShouldBeUnusableAsync(Service(answered), Token(answered));
    }

    [Fact]
    public async Task TamperedLink_ShouldBeRefused()
    {
        var store = new InMemoryStore { AllowWithoutSignIn = true };
        var token = Token(store);
        var other = Token(store, approvalId: Guid.NewGuid());

        // The payload of one link with the signature of another, and every single changed character of the payload.
        await ShouldBeUnusableAsync(Service(store), $"{token.Split('.')[0]}.{other.Split('.')[1]}");

        for (var i = 0; i < token.IndexOf('.') - 1; i++)
            (await Service(store).ViewAsync(token[..i] + (token[i] == 'A' ? 'B' : 'A') + token[(i + 1)..])).Should().BeNull();
    }

    [Fact]
    public async Task LinkOfAnotherInstallation_ShouldBeRefused()
    {
        var store = new InMemoryStore { AllowWithoutSignIn = true };

        await ShouldBeUnusableAsync(Service(store), Token(store, secret: "another-secret"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("a.b.c")]
    [InlineData("not base64!.x")]
    [InlineData("AQ.AQ")]
    public async Task Garbage_ShouldBeRefused(string token) => await ShouldBeUnusableAsync(Service(new InMemoryStore { AllowWithoutSignIn = true }), token);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ApprovalWithAForm_ShouldOnlyBeRejectable(bool allowWithoutSignIn)
    {
        var store = new InMemoryStore { RequiresForm = true, AllowWithoutSignIn = allowWithoutSignIn };
        var token = Token(store);
        var service = Service(store);

        Task<ApprovalLinkOutcome> Respond(ApprovalAnswer answer) => allowWithoutSignIn ? service.RespondAsLinkAsync(token, answer) : service.RespondAsUserAsync(token, _approver, "jane", answer);

        (await Respond(_approve)).Should().Be(ApprovalLinkOutcome.Unusable);
        (await Respond(_reject)).Should().Be(ApprovalLinkOutcome.Accepted);
    }

    private static async Task ShouldBeUnusableAsync(ApprovalLinkService service, string token)
    {
        (await service.ViewAsync(token)).Should().BeNull();
        (await service.OpenAsync(token, _approver)).Outcome.Should().Be(ApprovalLinkOutcome.Unusable);
        (await service.RespondAsUserAsync(token, _approver, "jane", _approve)).Should().Be(ApprovalLinkOutcome.Unusable);
        (await service.RespondAsLinkAsync(token, _approve)).Should().Be(ApprovalLinkOutcome.Unusable);
    }
}
