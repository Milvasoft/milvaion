using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Application.Execution;

/// <summary>
/// One counter to spend units from: a rate limit, or one key of a per-key rate limit, in its current window.
/// </summary>
/// <param name="Counter">Identity of the counter: project, limit and key value. The window is not part of it.</param>
/// <param name="ProjectId">Project of the limit.</param>
/// <param name="Name">Name of the limit.</param>
/// <param name="Key">Key value for a per-key limit; null otherwise.</param>
/// <param name="Units">Units to spend.</param>
/// <param name="Limit">Units the window allows.</param>
/// <param name="Window">The window.</param>
public sealed record RateLimitTake(string Counter, int ProjectId, string Name, string Key, int Units, int Limit, RateLimitWindow Window);

/// <summary>
/// Outcome of spending units from several counters at once.
/// </summary>
/// <param name="Allowed">Whether every counter had room and all units were spent.</param>
/// <param name="Full">The counter that was full; null when allowed.</param>
/// <param name="Used">Units already spent from the full counter in its window.</param>
/// <param name="RetryAt">When the window of the full counter ends.</param>
public sealed record RateLimitTakeResult(bool Allowed, RateLimitTake Full = null, int Used = 0, DateTime? RetryAt = null)
{
    /// <summary>All units were spent.</summary>
    public static RateLimitTakeResult Ok { get; } = new(true);
}

/// <summary>
/// How much of a rate limit is spent in its current window.
/// </summary>
/// <param name="Name">The limit.</param>
/// <param name="Used">Units spent; for a per-key limit the sum over its keys.</param>
/// <param name="Keys">For a per-key limit, the keys with the most units spent.</param>
/// <param name="WindowEndsAt">When the current window ends.</param>
public sealed record RateLimitUsage(string Name, int Used, List<RateLimitKeyUsage> Keys, DateTime WindowEndsAt);

/// <summary>
/// Units spent by one key of a per-key rate limit.
/// </summary>
public sealed record RateLimitKeyUsage(string Key, int Used);

/// <summary>
/// Whether a run may spend its rate limit units now.
/// </summary>
/// <param name="Allowed">Whether the units were spent.</param>
/// <param name="Reason">Why not; null when allowed.</param>
/// <param name="RetryAt">When the window that is full frees; null when allowed.</param>
public sealed record RateLimitDecision(bool Allowed, string Reason = null, DateTime? RetryAt = null);

/// <summary>
/// Spends named rate limits of a project: for the runs the gate sends, and for worker code that asks for units itself.
/// </summary>
public interface IRateLimitSpender
{
    /// <summary>
    /// Spends the units of every limit in <paramref name="uses"/>, or none when one of them is full.
    /// </summary>
    /// <param name="projectId">The project the limits belong to.</param>
    /// <param name="uses">The limits, keys and units.</param>
    /// <param name="input">Input the key expressions are evaluated against; null for literal keys.</param>
    /// <param name="owner">Who spends, for the log.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <param name="literalKeys">Whether the keys are values as they are (from worker code) rather than expressions.</param>
    Task<RateLimitDecision> TryConsumeAsync(int projectId, IEnumerable<RateLimitUse> uses, string input, string owner, CancellationToken cancellationToken, bool literalKeys = false);

    /// <summary>
    /// Forgets the cached limits of a project, after one of them changed.
    /// </summary>
    void Invalidate(int projectId);
}

/// <summary>
/// Counts rate limit units: in Redis, or in PostgreSQL when Milvaion runs without Redis.
/// </summary>
public interface IRateLimitCounters
{
    /// <summary>
    /// Spends the units of every take, or none of them when one counter has no room left in its window.
    /// </summary>
    Task<RateLimitTakeResult> TryTakeAsync(IReadOnlyList<RateLimitTake> takes, DateTime now, CancellationToken cancellationToken);

    /// <summary>
    /// What the given limits of a project spent in their current windows.
    /// </summary>
    /// <param name="projectId">The project.</param>
    /// <param name="limits">Name, window and whether per key, of each limit.</param>
    /// <param name="now">The current time.</param>
    /// <param name="topKeys">How many keys to return for a per-key limit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<List<RateLimitUsage>> GetUsageAsync(int projectId, IReadOnlyList<(string Name, RateLimitWindow Window, bool PerKey)> limits, DateTime now, int topKeys, CancellationToken cancellationToken);
}

/// <summary>
/// Windows, counters and validation of rate limits.
/// </summary>
public static class RateLimitRules
{
    /// <summary>Longest key value kept as it is in a counter; longer ones are hashed.</summary>
    public const int MaxKeyLength = 200;

    /// <summary>Most units a limit may allow in one window.</summary>
    public const int MaxLimit = 100_000_000;

    /// <summary>
    /// Length of a window.
    /// </summary>
    public static TimeSpan Length(RateLimitWindow window) => window switch
    {
        RateLimitWindow.Second => TimeSpan.FromSeconds(1),
        RateLimitWindow.Minute => TimeSpan.FromMinutes(1),
        RateLimitWindow.Hour => TimeSpan.FromHours(1),
        _ => TimeSpan.FromDays(1),
    };

    /// <summary>
    /// Start of the window that holds <paramref name="now"/> (UTC).
    /// </summary>
    public static DateTime WindowStart(RateLimitWindow window, DateTime now)
    {
        var ticks = Length(window).Ticks;
        var utc = now.Kind == DateTimeKind.Local ? now.ToUniversalTime() : now;

        return new DateTime(utc.Ticks - utc.Ticks % ticks, DateTimeKind.Utc);
    }

    /// <summary>
    /// End of the window that holds <paramref name="now"/>: when its units are free again.
    /// </summary>
    public static DateTime WindowEnd(RateLimitWindow window, DateTime now) => WindowStart(window, now) + Length(window);

    /// <summary>
    /// Identity of a counter. A key value longer than <see cref="MaxKeyLength"/> is replaced by its hash.
    /// </summary>
    public static string Counter(int projectId, string name, string key)
        => key == null ? $"{projectId}:{name}" : $"{projectId}:{name}:{KeyValue(key)}";

    /// <summary>
    /// A key value as counters store it: as it is, or its hash when longer than <see cref="MaxKeyLength"/>.
    /// </summary>
    public static string KeyValue(string key)
        => key.Length > MaxKeyLength ? "#" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key))) : key;

    /// <summary>
    /// The counters a run spends from: one per rate limit it uses that exists, with the units of the same counter added up.
    /// Units above the limit are cut to the limit, so such a run waits for a whole window instead of forever.
    /// </summary>
    /// <param name="projectId">Project of the run.</param>
    /// <param name="uses">The limits the run uses.</param>
    /// <param name="definitions">The limits of the project by name.</param>
    /// <param name="input">Input of the run, for key expressions.</param>
    /// <param name="unknown">Names that are used but not defined; they are left out.</param>
    /// <param name="literalKeys">Whether the keys are values as they are (from worker code) rather than expressions.</param>
    public static List<RateLimitTake> Takes(int projectId, IEnumerable<RateLimitUse> uses, IReadOnlyDictionary<string, RateLimit> definitions, string input, out List<string> unknown, bool literalKeys = false)
    {
        unknown = [];
        var takes = new Dictionary<string, RateLimitTake>(StringComparer.Ordinal);

        foreach (var use in uses ?? [])
        {
            var name = Normalize(use?.Name);

            if (name == null)
                continue;

            if (!definitions.TryGetValue(name, out var limit))
            {
                unknown.Add(name);
                continue;
            }

            var key = !limit.PerKey ? null : literalKeys ? use.Key ?? "" : ConcurrencyRules.EvaluateKey(use.Key, input) ?? "";
            var counter = Counter(projectId, name, key);
            var units = Math.Max(1, use.Units);

            takes[counter] = takes.TryGetValue(counter, out var earlier)
                ? earlier with { Units = Math.Min(limit.Limit, earlier.Units + units) }
                : new RateLimitTake(counter, projectId, name, key, Math.Min(limit.Limit, units), limit.Limit, limit.Window);
        }

        return [.. takes.Values.OrderBy(t => t.Counter, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The name as stored: trimmed and lower case; null when empty.
    /// </summary>
    public static string Normalize(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim().ToLowerInvariant();

    /// <summary>
    /// What is wrong with a rate limit definition, or null.
    /// </summary>
    public static string Check(string name, int limit)
    {
        if (Normalize(name) is not { } normalized || !ExecutionControlValidation.NamePattern().IsMatch(normalized))
            return "A limit name is 1 to 100 lower-case letters, digits, '.', '_' or '-' and starts with a letter or digit.";

        if (limit < 1 || limit > MaxLimit)
            return $"The limit must be between 1 and {MaxLimit}.";

        return null;
    }

    /// <summary>
    /// The text shown on a run that waits for a full limit.
    /// </summary>
    public static string WaitReason(RateLimitTakeResult result)
    {
        var full = result.Full;
        var key = full.Key == null ? "" : $" for key '{full.Key}'";

        return $"Waiting for rate limit '{full.Name}'{key}: {result.Used}/{full.Limit} units spent this {full.Window.ToString().ToLowerInvariant()}.";
    }
}
