using Microsoft.Extensions.Options;
using Fulow.Application.Interfaces.Secrets;
using System.Security.Cryptography;
using System.Text;

namespace Fulow.Infrastructure.Services.Secrets;

/// <summary>
/// AES-256-GCM encryption of database secrets with the key from <c>FulowConfig:Secrets:Database</c>.
/// </summary>
/// <remarks>
/// Stored format: <c>v1.</c> followed by base64 of nonce (12 bytes), tag (16 bytes) and cipher text. The binding
/// context (project and name) is the associated data, so a value moved to another row does not decrypt.
/// </remarks>
public sealed class AesGcmSecretCipher(IOptionsMonitor<SecretsOptions> options) : ISecretCipher
{
    private const string FormatPrefix = "v1.";
    private const int NonceSize = 12;
    private const int TagSize = 16;

    /// <inheritdoc/>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.CurrentValue.Database?.EncryptionKey);

    /// <inheritdoc/>
    public (string EncryptedValue, string KeyId) Encrypt(string value, string context)
    {
        var key = ParseKey(options.CurrentValue.Database?.EncryptionKey)
                  ?? throw new InvalidOperationException("Database secrets need an encryption key: set FulowConfig:Secrets:Database:EncryptionKey to base64 of 32 random bytes.");

        var plain = Encoding.UTF8.GetBytes(value ?? string.Empty);
        var buffer = new byte[NonceSize + TagSize + plain.Length];
        var nonce = buffer.AsSpan(0, NonceSize);
        var tag = buffer.AsSpan(NonceSize, TagSize);
        var cipher = buffer.AsSpan(NonceSize + TagSize);

        RandomNumberGenerator.Fill(nonce);

        using (var aes = new AesGcm(key, TagSize))
            aes.Encrypt(nonce, plain, cipher, tag, Encoding.UTF8.GetBytes(context ?? string.Empty));

        CryptographicOperations.ZeroMemory(plain);

        return (FormatPrefix + Convert.ToBase64String(buffer), KeyIdOf(key));
    }

    /// <inheritdoc/>
    public string Decrypt(string encryptedValue, string keyId, string context)
    {
        var key = FindKey(keyId);

        if (key == null)
            throw new InvalidOperationException(IsConfigured
                ? $"The key that encrypted this secret (id {keyId}) is not configured. Add it to FulowConfig:Secrets:Database:PreviousEncryptionKeys."
                : "Database secrets need an encryption key: FulowConfig:Secrets:Database:EncryptionKey is not set.");

        if (string.IsNullOrEmpty(encryptedValue) || !encryptedValue.StartsWith(FormatPrefix, StringComparison.Ordinal))
            throw new InvalidOperationException("The stored secret has an unknown format.");

        byte[] buffer;

        try
        {
            buffer = Convert.FromBase64String(encryptedValue[FormatPrefix.Length..]);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("The stored secret has an unknown format.");
        }

        if (buffer.Length < NonceSize + TagSize)
            throw new InvalidOperationException("The stored secret has an unknown format.");

        var plain = new byte[buffer.Length - NonceSize - TagSize];

        try
        {
            using var aes = new AesGcm(key, TagSize);

            foreach (var candidate in Contexts(context))
            {
                try
                {
                    aes.Decrypt(buffer.AsSpan(0, NonceSize), buffer.AsSpan(NonceSize + TagSize), buffer.AsSpan(NonceSize, TagSize), plain, Encoding.UTF8.GetBytes(candidate));

                    return Encoding.UTF8.GetString(plain);
                }
                catch (AuthenticationTagMismatchException)
                {
                    // The next context, if any.
                }
            }

            throw new InvalidOperationException("The stored secret could not be decrypted: it was changed, moved to another project or renamed outside Fulow.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>The prefix of the contexts values were encrypted under before Milvaion was renamed Fulow.</summary>
    public const string LegacyContextPrefix = "milvaion-";

    /// <summary>
    /// The contexts a value may have been encrypted under: the one given, and for a "fulow-" context the "milvaion-" one
    /// it had before the rename. A value is encrypted under the new context the next time it is saved.
    /// </summary>
    internal static IEnumerable<string> Contexts(string context)
    {
        context ??= string.Empty;

        yield return context;

        if (context.StartsWith("fulow-", StringComparison.Ordinal))
            yield return LegacyContextPrefix + context["fulow-".Length..];
    }

    /// <summary>
    /// Short, non-reversible id of a key: the first 8 bytes of its SHA-256, in hex.
    /// </summary>
    public static string KeyIdOf(byte[] key) => Convert.ToHexStringLower(SHA256.HashData(key).AsSpan(0, 8));

    private byte[] FindKey(string keyId)
    {
        var database = options.CurrentValue.Database;

        if (database == null)
            return null;

        foreach (var candidate in new[] { database.EncryptionKey }.Concat(database.PreviousEncryptionKeys ?? []))
        {
            var key = ParseKey(candidate);

            if (key != null && string.Equals(KeyIdOf(key), keyId, StringComparison.OrdinalIgnoreCase))
                return key;
        }

        return null;
    }

    private static byte[] ParseKey(string base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return null;

        byte[] key;

        try
        {
            key = Convert.FromBase64String(base64.Trim());
        }
        catch (FormatException)
        {
            throw new InvalidOperationException("FulowConfig:Secrets:Database:EncryptionKey is not valid base64.");
        }

        return key.Length == 32 ? key : throw new InvalidOperationException("FulowConfig:Secrets:Database:EncryptionKey must be 32 bytes (base64 of 32 random bytes).");
    }
}
