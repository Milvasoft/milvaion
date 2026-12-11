using FluentAssertions;
using Milvaion.Application.Audit;
using Milvaion.Domain;
using Milvaion.Domain.Enums;

namespace Milvaion.UnitTests.ApplicationTests.Audit;

[Trait("Application Unit Tests", "Audit chain: sealing and finding changed, missing or reordered rows.")]
public class AuditChainTests
{
    private static List<ActivityLog> Sealed(int count)
    {
        var rows = Enumerable.Range(1, count).Select(i => new ActivityLog
        {
            Id = i,
            UserName = $"user{i}",
            Activity = UserActivity.UpdateScheduledJob,
            ActivityDate = new DateTimeOffset(2026, 12, 11, 10, 0, i, TimeSpan.Zero),
            Outcome = AuditOutcome.Success,
            Details = "{\"request\":{\"Id\":" + i + "}}"
        }).ToList();

        long? index = null;
        string hash = null;

        foreach (var row in rows)
        {
            AuditChain.Seal(row, index, hash);
            index = row.ChainIndex;
            hash = row.Hash;
        }

        return rows;
    }

    private static string FirstProblem(IEnumerable<ActivityLog> rows)
    {
        ActivityLog previous = null;

        foreach (var row in rows)
        {
            var problem = AuditChain.Check(previous, row);

            if (problem is not null)
                return $"{row.ChainIndex}: {problem}";

            previous = row;
        }

        return null;
    }

    [Fact]
    public void Seal_ShouldChainEveryRowToTheOneBefore()
    {
        var rows = Sealed(5);

        rows.Select(r => r.ChainIndex).Should().Equal(1, 2, 3, 4, 5);
        rows[0].PreviousHash.Should().BeNull();
        rows[3].PreviousHash.Should().Be(rows[2].Hash);
        rows.Select(r => r.Hash).Should().OnlyHaveUniqueItems().And.AllSatisfy(h => h.Should().HaveLength(64));
        FirstProblem(rows).Should().BeNull();
    }

    [Fact]
    public void Check_ShouldFindAChangedRow()
    {
        var rows = Sealed(5);

        rows[2].UserName = "someone-else";

        FirstProblem(rows).Should().StartWith("3:");
    }

    [Fact]
    public void Check_ShouldFindARemovedRow_ButAcceptAMissingStart()
    {
        var rows = Sealed(6);

        // Retention removes the oldest rows: the chain simply starts later.
        FirstProblem(rows.Skip(2)).Should().BeNull();

        FirstProblem(rows.Where(r => r.ChainIndex != 4)).Should().StartWith("5:").And.Contain("missing");
    }

    [Fact]
    public void Check_ShouldFindARowWhoseHashWasRecomputedAlone()
    {
        var rows = Sealed(4);

        // Someone changes a row and recomputes its hash: the next row no longer follows it.
        rows[1].TargetId = "tampered";
        rows[1].Hash = AuditChain.ComputeHash(rows[1].PreviousHash, rows[1]);

        FirstProblem(rows).Should().StartWith("3:");
    }

    [Fact]
    public void Canonical_ShouldTellNullFromEmpty_AndFieldBoundaries()
    {
        var a = new ActivityLog { Id = 1, UserName = "ab", TargetType = "c", ActivityDate = DateTimeOffset.UnixEpoch };
        var b = new ActivityLog { Id = 1, UserName = "a", TargetType = "bc", ActivityDate = DateTimeOffset.UnixEpoch };
        var c = new ActivityLog { Id = 1, UserName = "ab", TargetType = "", ActivityDate = DateTimeOffset.UnixEpoch };
        var d = new ActivityLog { Id = 1, UserName = "ab", TargetType = null, ActivityDate = DateTimeOffset.UnixEpoch };

        new[] { a, b, c, d }.Select(AuditChain.Canonical).Should().OnlyHaveUniqueItems();
    }
}
