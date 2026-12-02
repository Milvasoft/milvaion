using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;

namespace Milvaion.Application.Features.IdentityProviders;

/// <summary>
/// Encrypts and decrypts the settings of an <see cref="IdentityProvider"/>.
/// </summary>
public static class IdentityProviderSettings
{
    /// <summary>
    /// Encrypts <paramref name="settings"/> into <paramref name="provider"/>. Its id and type must already be set.
    /// </summary>
    public static void Encrypt<T>(ISecretCipher cipher, IdentityProvider provider, T settings) where T : class
        => (provider.EncryptedSettings, provider.KeyId) = cipher.Encrypt(JsonSerializer.Serialize(settings), ContextFor(provider));

    /// <summary>
    /// Decrypts the settings of <paramref name="provider"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The settings do not decrypt. The message never contains them.</exception>
    /// <exception cref="JsonException">The settings are not valid JSON.</exception>
    public static T Decrypt<T>(ISecretCipher cipher, IdentityProvider provider) where T : class
        => JsonSerializer.Deserialize<T>(cipher.Decrypt(provider.EncryptedSettings, provider.KeyId, ContextFor(provider)))
           ?? throw new InvalidOperationException("The stored identity provider settings are empty.");

    private static string ContextFor(IdentityProvider provider) => $"milvaion-identity-provider:{provider.Id}:{provider.Type}";
}
