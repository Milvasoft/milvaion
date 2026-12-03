using FluentAssertions;
using Milvaion.Ai;
using System.Collections.Concurrent;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// MLV-WRK-12: an api key in job data creates a provider client; the cache of them stays bounded.
/// </summary>
[Trait("Application Unit Tests", "Bounded AI client cache.")]
public class BoundedClientCacheTests
{
    [Fact]
    public void ManyDifferentKeys_ShouldNotGrowTheCachePastItsLimit()
    {
        var cache = new ConcurrentDictionary<string, object>();

        for (var i = 0; i < 1000; i++)
            BoundedClientCache.GetOrAdd(cache, $"key-{i}", _ => new object());

        cache.Count.Should().BeLessThanOrEqualTo(BoundedClientCache.MaxEntries);
    }

    [Fact]
    public void TheSameKey_ShouldReuseItsClient()
    {
        var cache = new ConcurrentDictionary<string, object>();

        var first = BoundedClientCache.GetOrAdd(cache, "key", _ => new object());

        BoundedClientCache.GetOrAdd(cache, "key", _ => new object()).Should().BeSameAs(first);
    }
}
