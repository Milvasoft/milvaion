using System.Text.RegularExpressions;

namespace Milvaion.Application.Execution;

/// <summary>
/// Checks of the concurrency and rate limit settings of jobs and workflows.
/// </summary>
public static partial class ExecutionControlValidation
{
    /// <summary>
    /// Highest run limit of one key.
    /// </summary>
    public const int MaxRunsLimit = 10_000;

    /// <summary>
    /// Most rate limits one job spends from.
    /// </summary>
    public const int MaxRateLimitsPerJob = 10;

    /// <summary>
    /// Most units one run spends from one limit.
    /// </summary>
    public const int MaxUnits = 1_000_000;

    /// <summary>
    /// Lower case letters, digits, '-', '_' and '.', starting with a letter or digit, at most 100 characters.
    /// </summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,99}$")]
    public static partial Regex NamePattern();

    /// <summary>
    /// Message for a name that does not match <see cref="NamePattern"/>.
    /// </summary>
    public const string InvalidNameMessage = "Use lower case letters, digits, '-', '_' and '.', starting with a letter or digit (at most 100 characters).";

    /// <summary>
    /// Whether a group or rate limit name is valid. Null and empty are valid (no group).
    /// </summary>
    public static bool IsValidName(string name) => string.IsNullOrEmpty(name) || NamePattern().IsMatch(name);

    /// <summary>
    /// Why the concurrency settings are invalid, or null.
    /// </summary>
    public static string CheckConcurrency(string key, int? maxRuns, string group)
    {
        if (maxRuns is < 1 or > MaxRunsLimit)
            return $"Max runs must be between 1 and {MaxRunsLimit}.";

        if (key?.Length > 500)
            return "The concurrency key is longer than 500 characters.";

        if (ConcurrencyRules.ValidateKeyExpression(key) is string keyError)
            return $"The concurrency key is not a valid expression: {keyError}";

        if (!IsValidName(group))
            return $"Concurrency group: {InvalidNameMessage}";

        return null;
    }

    /// <summary>
    /// Why the rate limit uses are invalid, or null.
    /// </summary>
    public static string CheckRateLimits(IReadOnlyCollection<RateLimitUse> uses)
    {
        if (uses is null || uses.Count == 0)
            return null;

        if (uses.Count > MaxRateLimitsPerJob)
            return $"A job can spend from at most {MaxRateLimitsPerJob} rate limits.";

        foreach (var use in uses)
        {
            if (use is null || !NamePattern().IsMatch(use.Name ?? string.Empty))
                return $"Rate limit name '{use?.Name}': {InvalidNameMessage}";

            if (use.Units is < 1 or > MaxUnits)
                return $"Rate limit '{use.Name}': units must be between 1 and {MaxUnits}.";

            if (ConcurrencyRules.ValidateKeyExpression(use.Key) is string keyError)
                return $"Rate limit '{use.Name}': the key is not a valid expression: {keyError}";
        }

        if (uses.GroupBy(u => u.Name).Any(g => g.Count() > 1))
            return "Each rate limit can be listed once.";

        return null;
    }
}
