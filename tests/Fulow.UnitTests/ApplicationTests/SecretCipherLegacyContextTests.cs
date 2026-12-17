using FluentAssertions;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Application.Utils.Models.Options;
using Fulow.Infrastructure.Services.Secrets;
using Moq;
using System.Security.Cryptography;

namespace Fulow.UnitTests.ApplicationTests;

/// <summary>
/// Values encrypted before Milvaion was renamed Fulow carry "milvaion-" contexts; they are still read.
/// </summary>
[Trait("Application Unit Tests", "Secrets encrypted before the rename.")]
public class SecretCipherLegacyContextTests
{
    private static AesGcmSecretCipher Cipher()
    {
        var options = new SecretsOptions { Database = new DatabaseSecretsOptions { EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) } };

        return new AesGcmSecretCipher(Mock.Of<Microsoft.Extensions.Options.IOptionsMonitor<SecretsOptions>>(m => m.CurrentValue == options));
    }

    [Fact]
    public void Decrypt_ShouldReadAValueEncryptedUnderTheMilvaionContext()
    {
        var cipher = Cipher();
        var (encrypted, keyId) = cipher.Encrypt("s3cret", "milvaion-secret:4:smtp-password");

        cipher.Decrypt(encrypted, keyId, ISecretCipher.ContextFor(4, "smtp-password")).Should().Be("s3cret");
    }

    [Fact]
    public void Decrypt_ShouldStillRefuseAValueOfAnotherSecret()
    {
        var cipher = Cipher();
        var (encrypted, keyId) = cipher.Encrypt("s3cret", "milvaion-secret:4:smtp-password");

        var act = () => cipher.Decrypt(encrypted, keyId, ISecretCipher.ContextFor(5, "smtp-password"));

        act.Should().Throw<InvalidOperationException>().WithMessage("*could not be decrypted*");
    }

    [Fact]
    public void Decrypt_ShouldReadAValueEncryptedUnderTheFulowContext()
    {
        var cipher = Cipher();
        var (encrypted, keyId) = cipher.Encrypt("v", ISecretCipher.ContextFor(1, "a"));

        cipher.Decrypt(encrypted, keyId, ISecretCipher.ContextFor(1, "a")).Should().Be("v");
    }
}
