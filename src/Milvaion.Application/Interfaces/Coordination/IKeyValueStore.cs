namespace Milvaion.Application.Interfaces.Coordination;

/// <summary>
/// Small shared values with an optional expiry, visible to every API instance.
/// </summary>
public interface IKeyValueStore
{
    /// <summary>
    /// Gets a value, or null when it does not exist or has expired.
    /// </summary>
    Task<string> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a value, replacing any previous value and expiry.
    /// </summary>
    Task SetAsync(string key, string value, TimeSpan? ttl = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores a value only if the key does not exist. Exactly one concurrent caller gets true.
    /// </summary>
    Task<bool> TrySetAsync(string key, string value, TimeSpan ttl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a key.
    /// </summary>
    /// <returns>True if it existed.</returns>
    Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a key only if it still holds <paramref name="expectedValue"/>.
    /// </summary>
    /// <returns>True if it was deleted.</returns>
    Task<bool> DeleteIfEqualsAsync(string key, string expectedValue, CancellationToken cancellationToken = default);
}
