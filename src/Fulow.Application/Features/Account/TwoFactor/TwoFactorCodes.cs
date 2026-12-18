using Fulow.Application.Interfaces.Secrets;
using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Fulow.Application.Features.Account.TwoFactor;

/// <summary>
/// Time-based one-time passwords (RFC 6238: SHA-1, 30 seconds, 6 digits, what every authenticator app supports) and
/// recovery codes.
/// </summary>
public static class TwoFactorCodes
{
    /// <summary>Recovery codes made at once.</summary>
    public const int RecoveryCodeCount = 10;

    private const int _stepSeconds = 30;
    private const int _secretBytes = 20;
    private const int _recoveryCodeLength = 12;
    private const string _base32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A new secret, in base32 as authenticator apps take it.</summary>
    public static string NewSecret() => ToBase32(RandomNumberGenerator.GetBytes(_secretBytes));

    /// <summary>The address behind the QR code.</summary>
    public static string UriFor(string secret, string issuer, string userName)
        => $"otpauth://totp/{Uri.EscapeDataString(issuer)}:{Uri.EscapeDataString(userName)}?secret={secret}&issuer={Uri.EscapeDataString(issuer)}&algorithm=SHA1&digits=6&period={_stepSeconds}";

    /// <summary>The code of a secret at a time step.</summary>
    public static string CodeAt(string secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];

        BinaryPrimitives.WriteInt64BigEndian(counter, step);
#pragma warning disable CA5350 // RFC 6238 and the authenticator apps use HMAC-SHA1
        HMACSHA1.HashData(FromBase32(secret), counter, hash);
#pragma warning restore CA5350

        var offset = hash[^1] & 0x0F;
        var number = (BinaryPrimitives.ReadInt32BigEndian(hash[offset..]) & 0x7FFFFFFF) % 1_000_000;

        return number.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>The time step of a moment.</summary>
    public static long StepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / _stepSeconds;

    /// <summary>
    /// The step a code belongs to, or null when it is wrong. The steps before and after the current one count too, for
    /// clocks that are a little off. A step up to <paramref name="lastStep"/> was used already and does not count again.
    /// </summary>
    public static long? FindStep(string secret, string code, long lastStep, DateTimeOffset now)
    {
        var entered = Encoding.ASCII.GetBytes(Normalize(code));
        long? found = null;

        for (var step = StepOf(now) - 1; step <= StepOf(now) + 1; step++)
        {
            if (CryptographicOperations.FixedTimeEquals(entered, Encoding.ASCII.GetBytes(CodeAt(secret, step))) && step > lastStep)
                found = step;
        }

        return found;
    }

    /// <summary>New recovery codes, written in two groups.</summary>
    public static List<string> NewRecoveryCodes()
        => [.. Enumerable.Range(0, RecoveryCodeCount).Select(_ => RandomNumberGenerator.GetString(_base32, _recoveryCodeLength)).Select(c => $"{c[..6]}-{c[6..]}")];

    /// <summary>How a recovery code is stored. The codes are random (60 bits), so a plain hash is enough.</summary>
    public static string HashOf(string recoveryCode) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(recoveryCode))));

    /// <summary>
    /// Checks a code of the app or a recovery code, and uses it up on the user: the caller saves
    /// <see cref="User.TwoFactorLastStep"/> and <see cref="User.TwoFactorRecoveryCodes"/>.
    /// </summary>
    public static bool Use(User user, string code, ISecretCipher cipher, DateTimeOffset now)
    {
        var normalized = Normalize(code);

        if (normalized.Length == 6)
        {
            if (FindStep(Decrypt(user, cipher), normalized, user.TwoFactorLastStep, now) is not { } step)
                return false;

            user.TwoFactorLastStep = step;

            return true;
        }

        if (normalized.Length != _recoveryCodeLength || user.TwoFactorRecoveryCodes is not { Count: > 0 } codes)
            return false;

        var hash = HashOf(normalized);

        if (!codes.Contains(hash))
            return false;

        user.TwoFactorRecoveryCodes = [.. codes.Where(c => c != hash)];

        return true;
    }

    /// <summary>Keeps a new secret on the user, encrypted and bound to the account.</summary>
    public static void Encrypt(User user, string secret, ISecretCipher cipher)
        => (user.TwoFactorSecret, user.TwoFactorKeyId) = cipher.Encrypt(secret, ContextFor(user.Id));

    private static string Decrypt(User user, ISecretCipher cipher) => cipher.Decrypt(user.TwoFactorSecret, user.TwoFactorKeyId, ContextFor(user.Id));

    private static string ContextFor(int userId) => $"fulow-two-factor:{userId}";

    private static string Normalize(string code) => new([.. (code ?? string.Empty).Where(char.IsAsciiLetterOrDigit).Select(char.ToUpperInvariant)]);

    private static string ToBase32(byte[] data)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;

        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;

            while (bits >= 5)
            {
                bits -= 5;
                text.Append(_base32[(buffer >> bits) & 31]);
            }

            buffer &= (1 << bits) - 1;
        }

        return bits > 0 ? text.Append(_base32[(buffer << (5 - bits)) & 31]).ToString() : text.ToString();
    }

    private static byte[] FromBase32(string text)
    {
        var data = new List<byte>();
        int buffer = 0, bits = 0;

        foreach (var c in text)
        {
            buffer = (buffer << 5) | _base32.IndexOf(c, StringComparison.Ordinal);
            bits += 5;

            if (bits < 8)
                continue;

            bits -= 8;
            data.Add((byte)(buffer >> bits));
            buffer &= (1 << bits) - 1;
        }

        return [.. data];
    }
}
