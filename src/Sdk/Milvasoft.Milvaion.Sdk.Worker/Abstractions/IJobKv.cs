using System.Text.Json.Nodes;

namespace Milvasoft.Milvaion.Sdk.Worker.Abstractions;

/// <summary>
/// An entry of the project's key/value store.
/// </summary>
/// <param name="Namespace">Namespace.</param>
/// <param name="Key">Key.</param>
/// <param name="Value">The value as JSON.</param>
/// <param name="Version">Version; every write raises it. Pass it as the expected version to write only if nobody else wrote since.</param>
/// <param name="ExpiresAt">When it expires; null when it does not.</param>
public sealed record JobKvEntry(string Namespace, string Key, JsonNode Value, long Version, DateTime? ExpiresAt);

/// <summary>
/// The key/value store of the job's project (<c>context.Kv</c>): state kept between runs, such as watermarks, the last
/// processed id or counters. Workflows read the same values with KV nodes and <c>kv('key')</c>.
/// </summary>
/// <remarks>
/// <para>Keys are 1 to 200 letters, digits, '.', '_', '-', ':', '/' or '@'. The namespace is <c>default</c> when not given.</para>
/// <para>The worker reaches the store through the API: set <c>Worker:Kv:ApiBaseUrl</c> and <c>Worker:Kv:ApiKey</c> (a key
/// with the KvStoreManagement permissions of the project), or it uses those of the Http or Grpc transport.</para>
/// </remarks>
public interface IJobKv
{
    /// <summary>The value of a key; default when there is none.</summary>
    Task<T> GetAsync<T>(string key, string @namespace = null, CancellationToken cancellationToken = default);

    /// <summary>The entry of a key with its version; null when there is none.</summary>
    Task<JobKvEntry> GetEntryAsync(string key, string @namespace = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets a value. With <paramref name="expectedVersion"/> it writes only while the entry is at that version (0: only
    /// while there is none) and throws <see cref="KeyValue.KvVersionConflictException"/> otherwise.
    /// </summary>
    Task<JobKvEntry> SetAsync<T>(string key, T value, TimeSpan? ttl = null, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds <paramref name="by"/> to a counter atomically (a missing key counts as 0) and returns the new value. A ttl
    /// given sets the expiry; without one the current expiry stays.
    /// </summary>
    Task<decimal> IncrementAsync(string key, decimal by = 1, TimeSpan? ttl = null, string @namespace = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a key. Returns false when there was none. With <paramref name="expectedVersion"/> it deletes only at that version.
    /// </summary>
    Task<bool> DeleteAsync(string key, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default);
}
