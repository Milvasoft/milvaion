using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Secrets;

/// <summary>
/// Rules shared by the secret commands.
/// </summary>
public static partial class SecretRules
{
    /// <summary>
    /// Maximum length of a value. Larger blobs belong in a file store, not in job data.
    /// </summary>
    public const int MaxValueLength = 32 * 1024;

    /// <summary>
    /// Letters, digits, dot, dash and underscore; starts with a letter or digit. No colon (it selects a provider
    /// in a reference) and no <c>#</c> (it selects a key in Vault references).
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    public static partial Regex NamePattern();
}
