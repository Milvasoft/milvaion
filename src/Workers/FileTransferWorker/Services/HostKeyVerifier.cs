namespace FileTransferWorker.Services;

/// <summary>
/// Compares a server's host key with the fingerprint a connection expects.
/// </summary>
public static class HostKeyVerifier
{
    /// <summary>
    /// Whether <paramref name="expected"/> names the key whose fingerprints are given.
    /// </summary>
    /// <param name="expected">
    /// <c>SHA256:base64</c> (as <c>ssh-keygen -lf</c> prints it, padding optional), the bare base64 SHA-256 value,
    /// or MD5 as hex with or without colons, optionally prefixed with <c>MD5:</c>.
    /// </param>
    /// <param name="sha256Base64">SHA-256 fingerprint of the key, base64 without padding.</param>
    /// <param name="md5">MD5 fingerprint of the key.</param>
    public static bool Matches(string expected, string sha256Base64, byte[] md5)
    {
        if (string.IsNullOrWhiteSpace(expected))
            return false;

        var value = expected.Trim();

        if (value.StartsWith("MD5:", StringComparison.OrdinalIgnoreCase))
            return md5 != null && string.Equals(NormalizeHex(value[4..]), Convert.ToHexString(md5), StringComparison.OrdinalIgnoreCase);

        if (value.StartsWith("SHA256:", StringComparison.OrdinalIgnoreCase))
            value = value[7..];

        // MD5 written as 16 hex pairs
        var hex = NormalizeHex(value);

        if (hex.Length == 32 && hex.All(Uri.IsHexDigit) && md5 != null)
            return string.Equals(hex, Convert.ToHexString(md5), StringComparison.OrdinalIgnoreCase);

        if (string.IsNullOrEmpty(sha256Base64))
            return false;

        // Base64 is case-sensitive; only the padding may differ
        return string.Equals(value.TrimEnd('='), sha256Base64.TrimEnd('='), StringComparison.Ordinal);
    }

    /// <summary>
    /// The SHA-256 fingerprint in the form <c>ssh-keygen</c> prints, for messages.
    /// </summary>
    public static string Format(string sha256Base64) => "SHA256:" + sha256Base64?.TrimEnd('=');

    private static string NormalizeHex(string value) => value.Replace(":", "").Replace("-", "").Replace(" ", "").Trim();
}
