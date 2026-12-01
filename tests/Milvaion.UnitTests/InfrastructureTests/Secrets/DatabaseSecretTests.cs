using FluentAssertions;
using Milvaion.Application.Features.Secrets;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Services.Secrets;
using System.Security.Cryptography;

namespace Milvaion.UnitTests.InfrastructureTests.Secrets;

[Trait("Infrastructure Unit Tests", "Database secrets: encryption, project scoping and names.")]
public class DatabaseSecretTests
{
    private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private static (AesGcmSecretCipher Cipher, TestOptionsMonitor<SecretsOptions> Options) Cipher(string key = null)
    {
        var options = new TestOptionsMonitor<SecretsOptions>(new SecretsOptions { Database = new DatabaseSecretsOptions { EncryptionKey = key ?? NewKey() } });

        return (new AesGcmSecretCipher(options), options);
    }

    [Fact]
    public void Encrypt_ShouldRoundTripWithoutStoringThePlainValue()
    {
        var (cipher, _) = Cipher();
        const string value = "sk-ant-api03-very-secret\"ü\n";
        var context = ISecretCipher.ContextFor(7, "Claude-Key");

        var (encrypted, keyId) = cipher.Encrypt(value, context);

        encrypted.Should().StartWith("v1.").And.NotContain("very-secret");
        keyId.Should().HaveLength(16);
        cipher.Decrypt(encrypted, keyId, context).Should().Be(value);
    }

    [Fact]
    public void Encrypt_ShouldUseAFreshNonceEveryTime()
    {
        var (cipher, _) = Cipher();

        cipher.Encrypt("same", "ctx").EncryptedValue.Should().NotBe(cipher.Encrypt("same", "ctx").EncryptedValue);
    }

    [Fact]
    public void Decrypt_WithAnotherProjectOrName_ShouldFail()
    {
        var (cipher, _) = Cipher();
        var (encrypted, keyId) = cipher.Encrypt("value", ISecretCipher.ContextFor(1, "key"));

        var otherProject = () => cipher.Decrypt(encrypted, keyId, ISecretCipher.ContextFor(2, "key"));
        var otherName = () => cipher.Decrypt(encrypted, keyId, ISecretCipher.ContextFor(1, "other"));

        otherProject.Should().Throw<InvalidOperationException>().Which.Message.Should().NotContain("value");
        otherName.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ContextFor_ShouldIgnoreNameCase()
        => ISecretCipher.ContextFor(3, "Claude-Key").Should().Be(ISecretCipher.ContextFor(3, "claude-key"));

    [Fact]
    public void Decrypt_AfterKeyRotation_ShouldReadOldValuesThroughPreviousKeys()
    {
        var oldKey = NewKey();
        var (cipher, options) = Cipher(oldKey);
        var (encrypted, keyId) = cipher.Encrypt("old", "ctx");

        options.CurrentValue.Database.EncryptionKey = NewKey();

        var withoutOldKey = () => cipher.Decrypt(encrypted, keyId, "ctx");
        withoutOldKey.Should().Throw<InvalidOperationException>().WithMessage($"*{keyId}*PreviousEncryptionKeys*");

        options.CurrentValue.Database.PreviousEncryptionKeys = [oldKey];
        cipher.Decrypt(encrypted, keyId, "ctx").Should().Be("old");
        cipher.Encrypt("new", "ctx").KeyId.Should().NotBe(keyId);
    }

    [Fact]
    public void Cipher_WithoutKey_ShouldRefuse()
    {
        var cipher = new AesGcmSecretCipher(new TestOptionsMonitor<SecretsOptions>(new SecretsOptions()));

        cipher.IsConfigured.Should().BeFalse();
        cipher.Invoking(c => c.Encrypt("x", "ctx")).Should().Throw<InvalidOperationException>().WithMessage("*EncryptionKey*");
    }

    [Theory]
    [InlineData("c2hvcnQ=")]
    [InlineData("not base64!")]
    public void Cipher_WithMalformedKey_ShouldRefuse(string key)
    {
        var (cipher, _) = Cipher(key);

        cipher.Invoking(c => c.Encrypt("x", "ctx")).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Decrypt_WithTamperedValue_ShouldFail()
    {
        var (cipher, _) = Cipher();
        var (encrypted, keyId) = cipher.Encrypt("value", "ctx");
        var bytes = Convert.FromBase64String(encrypted[3..]);
        bytes[^1] ^= 1;

        cipher.Invoking(c => c.Decrypt("v1." + Convert.ToBase64String(bytes), keyId, "ctx")).Should().Throw<InvalidOperationException>();
        cipher.Invoking(c => c.Decrypt("garbage", keyId, "ctx")).Should().Throw<InvalidOperationException>();
    }

    [Theory]
    [InlineData("claude-api-key", true)]
    [InlineData("smtp.password_2", true)]
    [InlineData("A", true)]
    [InlineData("-leading-dash", false)]
    [InlineData("vault:path", false)]
    [InlineData("has space", false)]
    [InlineData("key#field", false)]
    [InlineData("", false)]
    public void NamePattern_ShouldAllowOnlyReferenceSafeNames(string name, bool valid)
        => SecretRules.NamePattern().IsMatch(name).Should().Be(valid);

    [Fact]
    public void DefaultProviderOrder_ShouldPutProjectSecretsFirst()
        => new SecretsOptions().Providers.Should().Equal("db", "env", "config");

    [Fact]
    public async Task Resolver_ShouldLookUpProjectSecretsInTheJobsProjectOnly()
    {
        var db = new FakeProjectSecretProvider();
        db.Values[(1, "api-key")] = "project-one";
        db.Values[(2, "api-key")] = "project-two";

        var env = new FakeSecretProvider("env");
        env.Values["api-key"] = "instance-wide";

        var options = new TestOptionsMonitor<SecretsOptions>(new SecretsOptions());
        var resolver = new SecretResolver([db, env], options, new SecretMasker(options, new ManualTimeProvider()));

        const string jobData = """{"key":"{{secret:api-key}}"}""";

        (await resolver.ResolveAsync(jobData, 1)).Should().Be("""{"key":"project-one"}""");
        (await resolver.ResolveAsync(jobData, 2)).Should().Be("""{"key":"project-two"}""");
        (await resolver.ResolveAsync(jobData, 3)).Should().Be("""{"key":"instance-wide"}""");

        // Without a project, project secrets are not consulted.
        (await resolver.ResolveAsync(jobData)).Should().Be("""{"key":"instance-wide"}""");

        // Cached per project: asking project 1 again does not hand out project 2's value.
        (await resolver.ResolveAsync(jobData, 1)).Should().Be("""{"key":"project-one"}""");
    }

    [Fact]
    public async Task Resolver_ExplicitDbReference_ShouldNotFallBackToOtherProviders()
    {
        var db = new FakeProjectSecretProvider();
        var env = new FakeSecretProvider("env");
        env.Values["api-key"] = "instance-wide";

        var options = new TestOptionsMonitor<SecretsOptions>(new SecretsOptions());
        var resolver = new SecretResolver([db, env], options, new SecretMasker(options, new ManualTimeProvider()));

        var act = () => resolver.ResolveAsync("""{"key":"{{secret:db:api-key}}"}""", 1);

        await act.Should().ThrowAsync<SecretResolutionException>();
    }

    private sealed class FakeProjectSecretProvider : IProjectSecretProvider
    {
        public string Name => DatabaseSecretProvider.ProviderName;

        public Dictionary<(int, string), string> Values { get; } = [];

        public Task<string> GetSecretAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string>(null);

        public Task<string> GetSecretAsync(string name, int projectId, CancellationToken cancellationToken = default)
            => Task.FromResult(Values.GetValueOrDefault((projectId, name)));
    }
}
