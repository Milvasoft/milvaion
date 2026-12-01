namespace Milvaion.Application.Interfaces.Secrets;

/// <summary>
/// Encrypts and decrypts the values of database secrets.
/// </summary>
public interface ISecretCipher
{
    /// <summary>
    /// True when an encryption key is configured. Database secrets can be neither saved nor read without one.
    /// </summary>
    bool IsConfigured { get; }

    /// <summary>
    /// Encrypts <paramref name="value"/> with the current key, bound to <paramref name="context"/>.
    /// </summary>
    /// <param name="value">Plain value.</param>
    /// <param name="context">Text the value is bound to (project and name). Decryption with another context fails.</param>
    /// <returns>The encrypted value and the id of the key that encrypted it.</returns>
    /// <exception cref="InvalidOperationException">No key is configured.</exception>
    (string EncryptedValue, string KeyId) Encrypt(string value, string context);

    /// <summary>
    /// Decrypts a value written by <see cref="Encrypt"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The key is not configured, or the value does not decrypt. The message never contains the value.</exception>
    string Decrypt(string encryptedValue, string keyId, string context);

    /// <summary>
    /// The binding context of a secret: project and lower-cased name.
    /// </summary>
    static string ContextFor(int projectId, string name) => $"milvaion-secret:{projectId}:{name?.ToLowerInvariant()}";
}
