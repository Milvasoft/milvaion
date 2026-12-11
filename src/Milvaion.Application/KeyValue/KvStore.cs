using System.Text.Json.Nodes;

namespace Milvaion.Application.KeyValue;

/// <summary>
/// Rows of the key/value store. Every write is conditional on the version read, so concurrent writers never overwrite
/// each other unnoticed: a write that lost the race returns false and <see cref="KvStore"/> reads again.
/// </summary>
/// <remarks>
/// Every method names the project explicitly: the workflow engine works without a project context.
/// </remarks>
public interface IKvRepository
{
    /// <summary>
    /// The entry, expired or not; null when there is none.
    /// </summary>
    Task<KvEntry> FindAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds an entry. False when one with the same namespace and key was added in the meantime.
    /// </summary>
    Task<bool> TryInsertAsync(KvEntry entry, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes the value, type, size, expiry, version and writer of <paramref name="entry"/> to the row with its id, if
    /// the row still has <paramref name="expectedVersion"/>. False otherwise.
    /// </summary>
    Task<bool> TryReplaceAsync(KvEntry entry, long expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the row with <paramref name="id"/> if it still has <paramref name="expectedVersion"/>. False otherwise.
    /// </summary>
    Task<bool> TryDeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default);

    /// <summary>
    /// The live values of several keys of a project, as JSON by <c>namespace/key</c>. Missing and expired keys are left out.
    /// </summary>
    Task<Dictionary<string, string>> GetValuesAsync(int projectId, IReadOnlyCollection<(string Namespace, string Key)> keys, DateTime now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes up to <paramref name="batchSize"/> entries that expired before <paramref name="now"/>. Returns how many.
    /// </summary>
    Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default);
}

/// <summary>
/// Outcome of a key/value store operation.
/// </summary>
public enum KvOutcome
{
    /// <summary>Done.</summary>
    Ok,

    /// <summary>There is no live entry with the key.</summary>
    NotFound,

    /// <summary>The entry does not have the expected version (or exists when it was expected not to).</summary>
    VersionConflict,

    /// <summary>The request is not valid: the key, the value, the time to live, or a value that is not a number.</summary>
    Invalid,
}

/// <summary>
/// Result of a key/value store operation: the outcome, the entry as it is after it, and why it failed.
/// </summary>
public sealed record KvResult(KvOutcome Outcome, KvEntry Entry = null, string Message = null)
{
    /// <summary>Whether the operation succeeded.</summary>
    public bool Succeeded => Outcome == KvOutcome.Ok;

    internal static KvResult Invalid(string message) => new(KvOutcome.Invalid, null, message);

    internal static KvResult Conflict(KvEntry current, string message) => new(KvOutcome.VersionConflict, current, message);
}

/// <summary>
/// A write to the store.
/// </summary>
public sealed record KvWrite
{
    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; init; }

    /// <summary>The key.</summary>
    public string Key { get; init; }

    /// <summary>The value.</summary>
    public JsonNode Value { get; init; }

    /// <summary>Seconds until the entry expires; null or 0 for no expiry.</summary>
    public long? TtlSeconds { get; init; }

    /// <summary>
    /// Write only if the entry has this version; 0 means only if there is no live entry. Null writes regardless.
    /// </summary>
    public long? ExpectedVersion { get; init; }

    /// <summary>Who writes.</summary>
    public string UpdatedBy { get; init; }
}

/// <summary>
/// An arithmetic operation on a number of the store.
/// </summary>
public enum KvArithmetic
{
    /// <summary>Adds the operand.</summary>
    Add,

    /// <summary>Subtracts the operand.</summary>
    Subtract,

    /// <summary>Multiplies by the operand.</summary>
    Multiply,

    /// <summary>Divides by the operand, which may not be 0.</summary>
    Divide,
}

/// <summary>
/// The key/value store: read, set (optionally only at a version), increment and delete, with time to live.
/// </summary>
public interface IKvStore
{
    /// <summary>The live entry with the key.</summary>
    Task<KvResult> GetAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default);

    /// <summary>Sets a value.</summary>
    Task<KvResult> SetAsync(int projectId, KvWrite write, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds <paramref name="by"/> to a number atomically; a missing entry starts at 0. <paramref name="ttlSeconds"/>
    /// sets a new expiry; null keeps the current one.
    /// </summary>
    Task<KvResult> IncrementAsync(int projectId, string ns, string key, decimal by, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds, subtracts, multiplies or divides a number by <paramref name="operand"/> atomically; a missing entry starts at 0.
    /// <paramref name="ttlSeconds"/> sets a new expiry; null keeps the current one.
    /// </summary>
    Task<KvResult> CalculateAsync(int projectId, string ns, string key, KvArithmetic operation, decimal operand, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default);

    /// <summary>Deletes an entry, optionally only at a version.</summary>
    Task<KvResult> DeleteAsync(int projectId, string ns, string key, long? expectedVersion, CancellationToken cancellationToken = default);
}

/// <summary>
/// <see cref="IKvStore"/> over <see cref="IKvRepository"/>: validation, expiry and the compare-and-swap loop.
/// </summary>
public sealed class KvStore(IKvRepository repository, TimeProvider timeProvider = null) : IKvStore
{
    private readonly IKvRepository _repository = repository;
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <inheritdoc/>
    public async Task<KvResult> GetAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default)
    {
        if (!TryNormalize(ns, key, out ns, out key, out var invalid))
            return invalid;

        var entry = await _repository.FindAsync(projectId, ns, key, cancellationToken);

        return KvRules.IsLive(entry, Now) ? new KvResult(KvOutcome.Ok, entry) : new KvResult(KvOutcome.NotFound, null, $"There is no key '{key}' in namespace '{ns}'.");
    }

    /// <inheritdoc/>
    public async Task<KvResult> SetAsync(int projectId, KvWrite write, CancellationToken cancellationToken = default)
    {
        if (!TryNormalize(write.Namespace, write.Key, out var ns, out var key, out var invalid))
            return invalid;

        if (write.ExpectedVersion < 0)
            return KvResult.Invalid("The expected version cannot be negative.");

        string json;
        KvValueType type;
        int size;

        try
        {
            (json, type, size) = KvRules.Serialize(write.Value);
            _ = KvRules.ExpiresAt(write.TtlSeconds, Now);
        }
        catch (ArgumentException ex)
        {
            return KvResult.Invalid(ex.Message);
        }

        return await WriteAsync(projectId, ns, key, write.UpdatedBy, write.ExpectedVersion, (_, now) => (json, type, size, KvRules.ExpiresAt(write.TtlSeconds, now)), cancellationToken);
    }

    /// <inheritdoc/>
    public Task<KvResult> IncrementAsync(int projectId, string ns, string key, decimal by, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default)
        => CalculateAsync(projectId, ns, key, KvArithmetic.Add, by, ttlSeconds, updatedBy, cancellationToken);

    /// <inheritdoc/>
    public async Task<KvResult> CalculateAsync(int projectId, string ns, string key, KvArithmetic operation, decimal operand, long? ttlSeconds, string updatedBy, CancellationToken cancellationToken = default)
    {
        if (!TryNormalize(ns, key, out ns, out key, out var invalid))
            return invalid;

        try
        {
            _ = KvRules.ExpiresAt(ttlSeconds, Now);
        }
        catch (ArgumentException ex)
        {
            return KvResult.Invalid(ex.Message);
        }

        try
        {
            return await WriteAsync(projectId, ns, key, updatedBy, null, (current, now) =>
            {
                var live = KvRules.IsLive(current, now);
                var json = KvRules.NumberJson(KvRules.Calculate(live ? current.Value : null, operation, operand));
                var expires = ttlSeconds is > 0 ? KvRules.ExpiresAt(ttlSeconds, now) : live ? current.ExpiresAt : null;

                return (json, KvValueType.Number, json.Length, expires);
            }, cancellationToken);
        }
        catch (ArgumentException ex)
        {
            return KvResult.Invalid(ex.Message);
        }
    }

    /// <inheritdoc/>
    public async Task<KvResult> DeleteAsync(int projectId, string ns, string key, long? expectedVersion, CancellationToken cancellationToken = default)
    {
        if (!TryNormalize(ns, key, out ns, out key, out var invalid))
            return invalid;

        for (var attempt = 0; attempt < KvRules.MaxWriteAttempts; attempt++)
        {
            var current = await _repository.FindAsync(projectId, ns, key, cancellationToken);

            if (!KvRules.IsLive(current, Now))
            {
                // An expired row is removed on the way; it was already gone for readers.
                if (current != null)
                    await _repository.TryDeleteAsync(current.Id, current.Version, cancellationToken);

                return expectedVersion is > 0
                    ? KvResult.Conflict(null, $"The key '{key}' does not exist, so it is not at version {expectedVersion}.")
                    : new KvResult(KvOutcome.NotFound, null, $"There is no key '{key}' in namespace '{ns}'.");
            }

            if (expectedVersion is long expected && current.Version != expected)
                return KvResult.Conflict(current, $"The key '{key}' is at version {current.Version}, not {expected}.");

            if (await _repository.TryDeleteAsync(current.Id, current.Version, cancellationToken))
                return new KvResult(KvOutcome.Ok, current);
        }

        return KvResult.Conflict(null, "The key changed too often while it was being deleted. Try again.");
    }

    private async Task<KvResult> WriteAsync(int projectId,
                                            string ns,
                                            string key,
                                            string updatedBy,
                                            long? expectedVersion,
                                            Func<KvEntry, DateTime, (string Json, KvValueType Type, int Size, DateTime? ExpiresAt)> produce,
                                            CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < KvRules.MaxWriteAttempts; attempt++)
        {
            var now = Now;
            var current = await _repository.FindAsync(projectId, ns, key, cancellationToken);
            var live = KvRules.IsLive(current, now);

            if (expectedVersion is long expected)
            {
                if (expected == 0 && live)
                    return KvResult.Conflict(current, $"The key '{key}' already exists (version {current.Version}).");

                if (expected > 0 && (!live || current.Version != expected))
                    return KvResult.Conflict(live ? current : null, live ? $"The key '{key}' is at version {current.Version}, not {expected}." : $"The key '{key}' does not exist, so it is not at version {expected}.");
            }

            var (json, type, size, expiresAt) = produce(current, now);

            if (current == null)
            {
                var entry = new KvEntry
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = projectId,
                    Namespace = ns,
                    Key = key,
                    Value = json,
                    ValueType = type,
                    Size = size,
                    ExpiresAt = expiresAt,
                    Version = 1,
                    UpdatedBy = Shorten(updatedBy),
                    CreationDate = now,
                    CreatorUserName = Shorten(updatedBy),
                };

                if (await _repository.TryInsertAsync(entry, cancellationToken))
                    return new KvResult(KvOutcome.Ok, entry);

                await BackOffAsync(attempt, cancellationToken);

                continue;
            }

            var replacement = new KvEntry
            {
                Id = current.Id,
                ProjectId = current.ProjectId,
                Namespace = current.Namespace,
                Key = current.Key,
                Value = json,
                ValueType = type,
                Size = size,
                ExpiresAt = expiresAt,
                // The version keeps rising across expiry, so an old expected version never matches a new entry.
                Version = current.Version + 1,
                UpdatedBy = Shorten(updatedBy),
                CreationDate = live ? current.CreationDate : now,
                CreatorUserName = live ? current.CreatorUserName : Shorten(updatedBy),
                LastModificationDate = now,
                LastModifierUserName = Shorten(updatedBy),
            };

            if (await _repository.TryReplaceAsync(replacement, current.Version, cancellationToken))
                return new KvResult(KvOutcome.Ok, replacement);

            await BackOffAsync(attempt, cancellationToken);
        }

        return KvResult.Conflict(null, "The key changed too often while it was being written. Try again.");
    }

    private static bool TryNormalize(string ns, string key, out string normalizedNamespace, out string normalizedKey, out KvResult invalid)
    {
        try
        {
            normalizedNamespace = KvRules.NormalizeNamespace(ns);
            normalizedKey = KvRules.NormalizeKey(key);
            invalid = null;

            return true;
        }
        catch (ArgumentException ex)
        {
            normalizedNamespace = normalizedKey = null;
            invalid = KvResult.Invalid(ex.Message);

            return false;
        }
    }

    // Writers that lost a race spread out before reading again, so a busy counter does not run out of attempts.
    private static Task BackOffAsync(int attempt, CancellationToken cancellationToken)
        => Task.Delay(Random.Shared.Next(1, 4 << Math.Min(attempt, 5)), cancellationToken);

    private static string Shorten(string text) => string.IsNullOrEmpty(text) ? null : text.Length <= 200 ? text : text[..200];
}
