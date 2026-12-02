using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Tokens and signatures of webhook triggers.
/// </summary>
public static class WorkflowTriggerToken
{
    /// <summary>
    /// How far the timestamp of a signed request may be from now.
    /// </summary>
    public static readonly TimeSpan TimestampTolerance = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Path of a webhook with the token.
    /// </summary>
    public static string GetPath(string token) => $"/hooks/{token}";

    /// <summary>
    /// A new random token, safe in a URL.
    /// </summary>
    public static string Create() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// SHA-256 of a text, in hex.
    /// </summary>
    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>
    /// Checks <c>X-Milvaion-Signature: sha256=&lt;hex&gt;</c>, the HMAC-SHA256 of <c>{timestamp}.{body}</c>.
    /// </summary>
    /// <param name="secret">The shared secret.</param>
    /// <param name="timestamp">Unix time in seconds, as sent.</param>
    /// <param name="signature">The signature, as sent.</param>
    /// <param name="body">The body, as sent.</param>
    /// <param name="now">Current time.</param>
    public static bool IsValidSignature(string secret, string timestamp, string signature, ReadOnlySpan<byte> body, DateTimeOffset now)
    {
        const string prefix = "sha256=";

        if (string.IsNullOrEmpty(secret) || signature?.StartsWith(prefix, StringComparison.Ordinal) != true || !long.TryParse(timestamp, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds))
            return false;

        if (Math.Abs(now.ToUnixTimeSeconds() - seconds) > TimestampTolerance.TotalSeconds)
            return false;

        Span<byte> sent = stackalloc byte[HMACSHA256.HashSizeInBytes];

        if (signature.Length != prefix.Length + (sent.Length * 2) || Convert.FromHexString(signature.AsSpan(prefix.Length), sent, out _, out _) != System.Buffers.OperationStatus.Done)
            return false;

        using var hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret));

        hmac.AppendData(Encoding.UTF8.GetBytes($"{timestamp}."));
        hmac.AppendData(body);

        return CryptographicOperations.FixedTimeEquals(hmac.GetHashAndReset(), sent);
    }
}
