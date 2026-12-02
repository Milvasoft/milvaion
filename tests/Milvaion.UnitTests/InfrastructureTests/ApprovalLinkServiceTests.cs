using FluentAssertions;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Services.Approvals;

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
                RequiresForm = RequiresForm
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

    private static ApprovalLinkService Service(InMemoryStore store, DateTimeOffset? now = null, string secret = "unit-test-secret", string appUrl = "https://milvaion.example.com/base")
        => new(new MilvaionConfig { ApiKey = new ApiKeyOptions { Secret = secret } },
               Options.Create(new AlertingOptions { MilvaionAppUrl = appUrl }),
               store,
               new FixedTime(now ?? _now));

    private static string Token(InMemoryStore store, string secret = "unit-test-secret", Guid? approvalId = null)
        => Service(store, secret: secret).CreateUrl(approvalId ?? store.ApprovalId, "jane", _now.AddHours(1).UtcDateTime).Split('#')[1];

    [Fact]
    public void CreateUrl_ShouldPutTheTokenInTheFragment()
    {
        var store = new InMemoryStore();

        Service(store).CreateUrl(store.ApprovalId, "jane", _now.AddHours(1).UtcDateTime).Should().StartWith("https://milvaion.example.com/base/approvals/link#");
        Service(store, appUrl: "").CreateUrl(store.ApprovalId, "jane", _now.AddHours(1).UtcDateTime).Should().BeNull();
    }

    [Fact]
    public async Task Respond_ShouldRecordTheAnswerOnce()
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var service = Service(store);

        (await service.RespondAsync(token, true, "ok", "10.0.0.1")).Should().BeTrue();
        (await service.RespondAsync(token, false, null, null)).Should().BeFalse();
        (await service.ViewAsync(token)).Should().BeNull();

        var decision = store.Decisions.Should().ContainSingle().Subject;
        decision.Approved.Should().BeTrue();
        decision.Responder.Should().Be("jane");
        decision.Comment.Should().Be("ok");
        decision.IpAddress.Should().Be("10.0.0.1");
    }

    [Fact]
    public async Task View_ShouldNeverAnswerOrUseUpTheLink()
    {
        var store = new InMemoryStore();
        var token = Token(store);

        for (var i = 0; i < 3; i++)
            (await Service(store).ViewAsync(token)).Title.Should().Be("Deploy");

        store.Decisions.Should().BeEmpty();
        store.UsedTokens.Should().BeEmpty();
    }

    [Fact]
    public async Task ExpiredLink_ShouldBeRefused()
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var later = Service(store, _now.AddHours(2));

        (await later.ViewAsync(token)).Should().BeNull();
        (await later.RespondAsync(token, true, null, null)).Should().BeFalse();
    }

    [Fact]
    public async Task ExpiredOrAnsweredApproval_ShouldBeRefused()
    {
        var expired = new InMemoryStore { ExpiresAt = _now.UtcDateTime };
        var answered = new InMemoryStore { IsPending = false };

        (await Service(expired).RespondAsync(Token(expired), true, null, null)).Should().BeFalse();
        (await Service(answered).RespondAsync(Token(answered), true, null, null)).Should().BeFalse();
    }

    [Fact]
    public async Task TamperedLink_ShouldBeRefused()
    {
        var store = new InMemoryStore();
        var token = Token(store);
        var other = Token(store, approvalId: Guid.NewGuid());

        // The payload of one link with the signature of another, and every single changed character of the payload.
        (await Service(store).ViewAsync($"{token.Split('.')[0]}.{other.Split('.')[1]}")).Should().BeNull();

        for (var i = 0; i < token.IndexOf('.') - 1; i++)
        {
            var changed = token[..i] + (token[i] == 'A' ? 'B' : 'A') + token[(i + 1)..];

            (await Service(store).ViewAsync(changed)).Should().BeNull();
        }
    }

    [Fact]
    public async Task LinkOfAnotherInstallation_ShouldBeRefused()
    {
        var store = new InMemoryStore();

        (await Service(store).RespondAsync(Token(store, secret: "another-secret"), true, null, null)).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("a.b.c")]
    [InlineData("not base64!.x")]
    [InlineData("AQ.AQ")]
    public async Task Garbage_ShouldBeRefused(string token)
        => (await Service(new InMemoryStore()).ViewAsync(token)).Should().BeNull();

    [Fact]
    public async Task ApprovalWithAForm_ShouldOnlyBeRejectable()
    {
        var store = new InMemoryStore { RequiresForm = true };
        var token = Token(store);

        (await Service(store).RespondAsync(token, true, null, null)).Should().BeFalse();
        (await Service(store).RespondAsync(token, false, null, null)).Should().BeTrue();
    }
}
