using FluentAssertions;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvaion.Application.KeyValue;
using Milvaion.Domain;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.KeyValue;

public class KvStoreTests
{
    private const int _project = 7;

    private readonly InMemoryKvRepository _repository = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));

    private KvStore Store => new(_repository, _time);

    [Fact]
    public async Task Set_ThenGet_ShouldReturnTheValueAtVersionOne()
    {
        var set = await Store.SetAsync(_project, new KvWrite { Key = "last-id", Value = JsonValue.Create(42), UpdatedBy = "tester" });

        set.Outcome.Should().Be(KvOutcome.Ok);
        set.Entry.Version.Should().Be(1);
        set.Entry.Namespace.Should().Be(KvRules.DefaultNamespace);

        var get = await Store.GetAsync(_project, null, "last-id");

        get.Entry.Value.Should().Be("42");
        get.Entry.UpdatedBy.Should().Be("tester");
    }

    [Fact]
    public async Task Get_ShouldNotSeeOtherProjects()
    {
        await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create("x") });

        (await Store.GetAsync(_project + 1, null, "k")).Outcome.Should().Be(KvOutcome.NotFound);
    }

    [Fact]
    public async Task Set_WithExpectedVersion_ShouldOnlyWriteAtThatVersion()
    {
        (await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create(1), ExpectedVersion = 0 })).Outcome.Should().Be(KvOutcome.Ok);
        (await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create(2), ExpectedVersion = 0 })).Outcome.Should().Be(KvOutcome.VersionConflict);

        var stale = await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create(3), ExpectedVersion = 5 });

        stale.Outcome.Should().Be(KvOutcome.VersionConflict);
        stale.Entry.Version.Should().Be(1, "a conflict reports the current entry");

        var ok = await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create(4), ExpectedVersion = 1 });

        ok.Outcome.Should().Be(KvOutcome.Ok);
        ok.Entry.Version.Should().Be(2);
        ok.Entry.Value.Should().Be("4");
    }

    [Fact]
    public async Task Ttl_ShouldHideTheEntryOnceExpired_AndKeepTheVersionRising()
    {
        await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create("a"), TtlSeconds = 60 });

        _time.Advance(TimeSpan.FromSeconds(59));
        (await Store.GetAsync(_project, null, "k")).Outcome.Should().Be(KvOutcome.Ok);

        _time.Advance(TimeSpan.FromSeconds(2));
        (await Store.GetAsync(_project, null, "k")).Outcome.Should().Be(KvOutcome.NotFound);

        // Only-if-absent succeeds over an expired entry, at a version an old reader cannot match.
        var again = await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create("b"), ExpectedVersion = 0 });

        again.Outcome.Should().Be(KvOutcome.Ok);
        again.Entry.Version.Should().Be(2);
        again.Entry.ExpiresAt.Should().BeNull();
    }

    [Fact]
    public async Task Increment_ShouldStartAtZero_AndAddDecimals()
    {
        (await Store.IncrementAsync(_project, null, "count", 1, null, null)).Entry.Value.Should().Be("1");
        (await Store.IncrementAsync(_project, null, "count", 2.5m, null, null)).Entry.Value.Should().Be("3.5");
        (await Store.IncrementAsync(_project, null, "count", -3.5m, null, null)).Entry.Value.Should().Be("0");
    }

    [Fact]
    public async Task Calculate_ShouldSubtractMultiplyAndDivide_StartingAtZero()
    {
        (await Store.CalculateAsync(_project, null, "n", KvArithmetic.Subtract, 4, null, null)).Entry.Value.Should().Be("-4");
        (await Store.CalculateAsync(_project, null, "n", KvArithmetic.Multiply, -2.5m, null, null)).Entry.Value.Should().Be("10");
        (await Store.CalculateAsync(_project, null, "n", KvArithmetic.Divide, 4, null, null)).Entry.Value.Should().Be("2.5");
        (await Store.CalculateAsync(_project, null, "n", KvArithmetic.Add, 0.5m, null, null)).Entry.Value.Should().Be("3");
        (await Store.CalculateAsync(_project, null, "fresh", KvArithmetic.Multiply, 7, null, null)).Entry.Value.Should().Be("0");
    }

    [Fact]
    public async Task Calculate_DivideByZero_ShouldBeInvalid_AndLeaveTheValue()
    {
        await Store.CalculateAsync(_project, null, "n", KvArithmetic.Add, 9, null, null);

        var result = await Store.CalculateAsync(_project, null, "n", KvArithmetic.Divide, 0, null, null);

        result.Outcome.Should().Be(KvOutcome.Invalid);
        result.Message.Should().Contain("divided by 0");
        (await Store.GetAsync(_project, null, "n")).Entry.Value.Should().Be("9");
    }

    [Fact]
    public async Task Increment_OfANonNumber_ShouldBeInvalid()
    {
        await Store.SetAsync(_project, new KvWrite { Key = "name", Value = JsonValue.Create("Ada") });

        (await Store.IncrementAsync(_project, null, "name", 1, null, null)).Outcome.Should().Be(KvOutcome.Invalid);
    }

    [Fact]
    public async Task Increment_ShouldKeepTheExpiry_UnlessATtlIsGiven()
    {
        await Store.IncrementAsync(_project, null, "c", 1, 100, null);

        var kept = await Store.IncrementAsync(_project, null, "c", 1, null, null);

        kept.Entry.ExpiresAt.Should().Be(_time.GetUtcNow().UtcDateTime.AddSeconds(100));

        var moved = await Store.IncrementAsync(_project, null, "c", 1, 500, null);

        moved.Entry.ExpiresAt.Should().Be(_time.GetUtcNow().UtcDateTime.AddSeconds(500));
    }

    [Fact]
    public async Task ParallelIncrements_ShouldNotLoseUpdates()
    {
        var store = new KvStore(_repository, TimeProvider.System);
        const int writers = 40;

        var results = await Task.WhenAll(Enumerable.Range(0, writers).Select(_ => Task.Run(() => store.IncrementAsync(_project, "counters", "hits", 1, null, null))));

        results.Should().OnlyContain(r => r.Outcome == KvOutcome.Ok);
        (await store.GetAsync(_project, "counters", "hits")).Entry.Value.Should().Be(writers.ToString());
        (await store.GetAsync(_project, "counters", "hits")).Entry.Version.Should().Be(writers);
    }

    [Fact]
    public async Task Delete_ShouldHonourTheExpectedVersion()
    {
        await Store.SetAsync(_project, new KvWrite { Key = "k", Value = JsonValue.Create(1) });

        (await Store.DeleteAsync(_project, null, "k", 9)).Outcome.Should().Be(KvOutcome.VersionConflict);
        (await Store.DeleteAsync(_project, null, "k", 1)).Outcome.Should().Be(KvOutcome.Ok);
        (await Store.DeleteAsync(_project, null, "k", null)).Outcome.Should().Be(KvOutcome.NotFound);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData(null, "-starts-with-dash")]
    [InlineData(null, "has space")]
    [InlineData("Bad Namespace", "k")]
    public async Task InvalidNames_ShouldBeRefused(string ns, string key)
        => (await Store.SetAsync(_project, new KvWrite { Namespace = ns, Key = key, Value = JsonValue.Create(1) })).Outcome.Should().Be(KvOutcome.Invalid);

    [Fact]
    public async Task TooLargeValue_ShouldBeRefused()
        => (await Store.SetAsync(_project, new KvWrite { Key = "big", Value = JsonValue.Create(new string('x', KvRules.MaxValueBytes + 1)) })).Outcome.Should().Be(KvOutcome.Invalid);

    [Fact]
    public void Namespace_ShouldBeLowerCased() => KvRules.NormalizeNamespace(" Orders ").Should().Be("orders");

    internal sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    /// <summary>
    /// The repository contract with the guarantees of the database: unique keys and conditional updates.
    /// </summary>
    internal sealed class InMemoryKvRepository : IKvRepository
    {
        private readonly Lock _lock = new();
        private readonly List<KvEntry> _rows = [];

        public Task<KvEntry> FindAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                return Task.FromResult(Copy(_rows.Find(r => r.ProjectId == projectId && r.Namespace == ns && r.Key == key)));
        }

        public Task<bool> TryInsertAsync(KvEntry entry, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                if (_rows.Exists(r => r.ProjectId == entry.ProjectId && r.Namespace == entry.Namespace && r.Key == entry.Key))
                    return Task.FromResult(false);

                _rows.Add(Copy(entry));

                return Task.FromResult(true);
            }
        }

        public Task<bool> TryReplaceAsync(KvEntry entry, long expectedVersion, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                var index = _rows.FindIndex(r => r.Id == entry.Id && r.Version == expectedVersion);

                if (index < 0)
                    return Task.FromResult(false);

                _rows[index] = Copy(entry);

                return Task.FromResult(true);
            }
        }

        public Task<bool> TryDeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                return Task.FromResult(_rows.RemoveAll(r => r.Id == id && r.Version == expectedVersion) > 0);
        }

        public Task<Dictionary<string, string>> GetValuesAsync(int projectId, IReadOnlyCollection<(string Namespace, string Key)> keys, DateTime now, CancellationToken cancellationToken = default)
        {
            lock (_lock)
            {
                return Task.FromResult(_rows.Where(r => r.ProjectId == projectId && KvRules.IsLive(r, now) && keys.Contains((r.Namespace, r.Key)))
                                            .ToDictionary(r => $"{r.Namespace}/{r.Key}", r => r.Value));
            }
        }

        public Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default)
        {
            lock (_lock)
                return Task.FromResult(_rows.RemoveAll(r => !KvRules.IsLive(r, now)));
        }

        private static KvEntry Copy(KvEntry entry) => entry == null ? null : new KvEntry
        {
            Id = entry.Id,
            ProjectId = entry.ProjectId,
            Namespace = entry.Namespace,
            Key = entry.Key,
            Value = entry.Value,
            ValueType = entry.ValueType,
            Size = entry.Size,
            ExpiresAt = entry.ExpiresAt,
            Version = entry.Version,
            UpdatedBy = entry.UpdatedBy,
            CreationDate = entry.CreationDate,
            CreatorUserName = entry.CreatorUserName,
        };
    }
}
