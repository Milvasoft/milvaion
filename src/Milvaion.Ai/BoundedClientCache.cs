using System.Collections.Concurrent;

namespace Milvaion.Ai;

/// <summary>
/// Keeps at most <see cref="MaxEntries"/> provider clients. A client is cached per api key, and job data can bring its own
/// key, so an unbounded cache would grow with every key a job author sends and keep all of them in memory (MLV-WRK-12).
/// </summary>
public static class BoundedClientCache
{
    /// <summary>
    /// Most clients a provider keeps. Past it the cache starts over; clients are cheap to create again.
    /// </summary>
    public const int MaxEntries = 64;

    /// <summary>
    /// Returns the cached client for <paramref name="key"/>, creating it, and first emptying a full cache.
    /// </summary>
    public static TValue GetOrAdd<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache, TKey key, Func<TKey, TValue> create, int maxEntries = MaxEntries)
    {
        if (cache.TryGetValue(key, out var existing))
            return existing;

        if (cache.Count >= maxEntries)
            cache.Clear();

        return cache.GetOrAdd(key, create);
    }
}
