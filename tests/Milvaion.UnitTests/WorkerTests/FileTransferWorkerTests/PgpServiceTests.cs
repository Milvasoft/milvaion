using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using FileTransferWorker.Services;
using FluentAssertions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using PgpCore;

namespace Milvaion.UnitTests.WorkerTests.FileTransferWorkerTests;

/// <summary>
/// Generates two throwaway key pairs once for all PGP tests.
/// </summary>
public sealed class PgpKeysFixture
{
    public PgpKeysFixture()
    {
        (AlicePublic, AlicePrivate) = Generate("alice@example.test", AlicePassphrase);
        (BobPublic, BobPrivate) = Generate("bob@example.test", BobPassphrase);
    }

    public const string AlicePassphrase = "alice-test-passphrase";
    public const string BobPassphrase = "bob-test-passphrase";

    public string AlicePublic { get; }
    public string AlicePrivate { get; }
    public string BobPublic { get; }
    public string BobPrivate { get; }

    private static (string Public, string Private) Generate(string user, string passphrase)
    {
        using var pgp = new PGP();
        using var publicKey = new MemoryStream();
        using var privateKey = new MemoryStream();

        pgp.GenerateKeyAsync(publicKey, privateKey, user, passphrase, strength: 1024).GetAwaiter().GetResult();

        return (System.Text.Encoding.ASCII.GetString(publicKey.ToArray()), System.Text.Encoding.ASCII.GetString(privateKey.ToArray()));
    }
}

[Trait("Worker Unit Tests", "FileTransferWorker PGP encrypt, decrypt, sign and verify.")]
public sealed class PgpServiceTests(PgpKeysFixture keys) : IClassFixture<PgpKeysFixture>, IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "milvaion-pgp-tests", Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Write(string name, string content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllText(path, content);

        return path;
    }

    private string PathOf(string name) => Path.Combine(_root, name);

    // Alice sends to Bob: encrypts for Bob's public key, signs with her private key
    private PgpKeyMaterial ToBob(bool withAliceSignature = false) => new([keys.BobPublic], withAliceSignature ? keys.AlicePrivate : null, withAliceSignature ? PgpKeysFixture.AlicePassphrase : null);

    private PgpKeyMaterial BobReads(string senderPublic = null) => new(senderPublic == null ? [] : [senderPublic], keys.BobPrivate, PgpKeysFixture.BobPassphrase);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EncryptDecrypt_ShouldRoundTrip(bool armor)
    {
        var input = Write("invoice.csv", "id,total\n1,42.50\n");

        await PgpService.EncryptAsync(input, PathOf("invoice.csv.pgp"), ToBob(), sign: false, armor);

        var encrypted = await File.ReadAllBytesAsync(PathOf("invoice.csv.pgp"));
        System.Text.Encoding.ASCII.GetString(encrypted).Contains("42.50").Should().BeFalse();

        if (armor)
            System.Text.Encoding.ASCII.GetString(encrypted).Should().StartWith("-----BEGIN PGP MESSAGE-----");

        await PgpService.DecryptAsync(PathOf("invoice.csv.pgp"), PathOf("decrypted.csv"), BobReads(), verify: false);

        File.ReadAllText(PathOf("decrypted.csv")).Should().Be("id,total\n1,42.50\n");
    }

    [Fact]
    public async Task Decrypt_WithTheWrongKey_ShouldFailPermanently()
    {
        var input = Write("secret.txt", "for bob only");

        await PgpService.EncryptAsync(input, PathOf("secret.txt.pgp"), ToBob(), false, false);

        var aliceTries = new PgpKeyMaterial([], keys.AlicePrivate, PgpKeysFixture.AlicePassphrase);
        var act = () => PgpService.DecryptAsync(PathOf("secret.txt.pgp"), PathOf("out.txt"), aliceTries, false);

        await act.Should().ThrowAsync<Exception>();
        File.Exists(PathOf("out.txt")).Should().BeFalse();
    }

    [Fact]
    public async Task InvalidKeyMaterial_ShouldFailPermanently_NotBeRetried()
    {
        var input = Write("plain.txt", "hello");

        await PgpService.EncryptAsync(input, PathOf("plain.txt.pgp"), ToBob(), false, false);

        var encrypt = () => PgpService.EncryptAsync(input, PathOf("x.pgp"), new PgpKeyMaterial(["not a key\n"], null, null), false, false);
        var encryptAndSign = () => PgpService.EncryptAsync(input, PathOf("y.pgp"), new PgpKeyMaterial([keys.BobPublic], "not a key\n", "x"), true, false);
        var decrypt = () => PgpService.DecryptAsync(PathOf("plain.txt.pgp"), PathOf("x.out"), new PgpKeyMaterial([], "not a key\n", "x"), false);
        var sign = () => PgpService.SignAsync(input, PathOf("x.sig"), new PgpKeyMaterial([], "not a key\n", "x"), PgpSignatureMode.Detached, false);

        (await encrypt.Should().ThrowAsync<PermanentJobException>()).WithMessage("*key*");
        await encryptAndSign.Should().ThrowAsync<PermanentJobException>();
        await decrypt.Should().ThrowAsync<PermanentJobException>();
        await sign.Should().ThrowAsync<PermanentJobException>();
        File.Exists(PathOf("x.pgp")).Should().BeFalse();
    }

    [Fact]
    public async Task Verify_WithAnInvalidPublicKey_ShouldFailPermanently()
    {
        var input = Write("signed.txt", "hello");

        await PgpService.SignAsync(input, PathOf("signed.txt.sig"), new PgpKeyMaterial([], keys.AlicePrivate, PgpKeysFixture.AlicePassphrase), PgpSignatureMode.Detached, false);

        var verify = () => PgpService.VerifyAsync(input, PathOf("signed.txt.sig"), null, new PgpKeyMaterial(["not a key\n"], null, null), PgpSignatureMode.Detached);

        await verify.Should().ThrowAsync<PermanentJobException>();
    }

    [Fact]
    public async Task EncryptAndSign_ThenDecryptAndVerify_ShouldCheckTheSender()
    {
        var input = Write("payroll.txt", "salaries");

        await PgpService.EncryptAsync(input, PathOf("payroll.txt.pgp"), ToBob(withAliceSignature: true), sign: true, armor: false);

        await PgpService.DecryptAsync(PathOf("payroll.txt.pgp"), PathOf("payroll.out"), BobReads(keys.AlicePublic), verify: true);
        File.ReadAllText(PathOf("payroll.out")).Should().Be("salaries");

        // Claiming Bob signed it must fail
        var wrongSender = () => PgpService.DecryptAsync(PathOf("payroll.txt.pgp"), PathOf("payroll2.out"), BobReads(keys.BobPublic), verify: true);

        await wrongSender.Should().ThrowAsync<Exception>();
    }

    [Fact]
    public async Task DetachedSignature_ShouldVerifyAndDetectTampering()
    {
        var input = Write("release.zip", "binary-ish content");
        var aliceSigns = new PgpKeyMaterial([], keys.AlicePrivate, PgpKeysFixture.AlicePassphrase);
        var aliceVerifies = new PgpKeyMaterial([keys.AlicePublic], null, null);

        await PgpService.SignAsync(input, PathOf("release.zip.sig"), aliceSigns, PgpSignatureMode.Detached, armor: false);

        (await PgpService.VerifyAsync(input, PathOf("release.zip.sig"), null, aliceVerifies, PgpSignatureMode.Detached)).Should().BeTrue();

        // Another signer's key does not verify it
        (await PgpService.VerifyAsync(input, PathOf("release.zip.sig"), null, new PgpKeyMaterial([keys.BobPublic], null, null), PgpSignatureMode.Detached)).Should().BeFalse();

        File.WriteAllText(input, "binary-ish content, changed");

        (await PgpService.VerifyAsync(input, PathOf("release.zip.sig"), null, aliceVerifies, PgpSignatureMode.Detached)).Should().BeFalse();
    }

    [Fact]
    public async Task AttachedSignature_ShouldVerifyAndExtractTheContent()
    {
        var input = Write("note.txt", "signed note");
        var aliceSigns = new PgpKeyMaterial([], keys.AlicePrivate, PgpKeysFixture.AlicePassphrase);

        await PgpService.SignAsync(input, PathOf("note.txt.pgp"), aliceSigns, PgpSignatureMode.Attached, armor: true);

        var verified = await PgpService.VerifyAsync(PathOf("note.txt.pgp"), null, PathOf("note.extracted.txt"), new PgpKeyMaterial([keys.AlicePublic], null, null), PgpSignatureMode.Attached);

        verified.Should().BeTrue();
        File.ReadAllText(PathOf("note.extracted.txt")).Should().Be("signed note");
    }

    [Fact]
    public async Task ClearSignature_ShouldVerifyAndDetectTampering()
    {
        var input = Write("statement.txt", "I owe nothing.");
        var aliceSigns = new PgpKeyMaterial([], keys.AlicePrivate, PgpKeysFixture.AlicePassphrase);
        var aliceVerifies = new PgpKeyMaterial([keys.AlicePublic], null, null);

        await PgpService.SignAsync(input, PathOf("statement.txt.asc"), aliceSigns, PgpSignatureMode.Clear, armor: true);

        var signed = File.ReadAllText(PathOf("statement.txt.asc"));
        signed.Should().Contain("BEGIN PGP SIGNED MESSAGE").And.Contain("I owe nothing.");

        (await PgpService.VerifyAsync(PathOf("statement.txt.asc"), null, null, aliceVerifies, PgpSignatureMode.Clear)).Should().BeTrue();

        File.WriteAllText(PathOf("statement.txt.asc"), signed.Replace("I owe nothing.", "I owe everything."));

        (await PgpService.VerifyAsync(PathOf("statement.txt.asc"), null, null, aliceVerifies, PgpSignatureMode.Clear)).Should().BeFalse();
    }

    [Fact]
    public async Task MissingKeys_ShouldFailPermanently()
    {
        var input = Write("x.txt", "x");

        await ((Func<Task>)(() => PgpService.EncryptAsync(input, PathOf("x.pgp"), new PgpKeyMaterial([], null, null), false, false))).Should().ThrowAsync<PermanentJobException>();
        await ((Func<Task>)(() => PgpService.EncryptAsync(input, PathOf("x.pgp"), ToBob(), sign: true, false))).Should().ThrowAsync<PermanentJobException>();
        await ((Func<Task>)(() => PgpService.DecryptAsync(input, PathOf("x.out"), new PgpKeyMaterial([keys.BobPublic], null, null), false))).Should().ThrowAsync<PermanentJobException>();
        await ((Func<Task>)(() => PgpService.SignAsync(input, PathOf("x.sig"), new PgpKeyMaterial([], null, null), PgpSignatureMode.Detached, false))).Should().ThrowAsync<PermanentJobException>();
        await ((Func<Task>)(() => PgpService.VerifyAsync(input, PathOf("x.sig"), null, new PgpKeyMaterial([], keys.BobPrivate, null), PgpSignatureMode.Detached))).Should().ThrowAsync<PermanentJobException>();
    }

    [Fact]
    public void ResolveKeys_ShouldUseNamedKeysOrInlineKeysButNotBoth()
    {
        var options = new FileTransferWorkerOptions
        {
            PgpKeys = new() { ["Partner"] = new() { PublicKey = keys.BobPublic, PrivateKey = keys.AlicePrivate, Passphrase = PgpKeysFixture.AlicePassphrase } },
        };

        var named = PgpService.ResolveKeys("partner", null, null, null, options);

        named.PublicKeys.Should().ContainSingle();
        named.PrivateKey.Should().NotBeNull();
        named.Passphrase.Should().Be(PgpKeysFixture.AlicePassphrase);

        var inline = PgpService.ResolveKeys(null, [keys.BobPublic, " "], null, null, options);

        inline.PublicKeys.Should().ContainSingle();
        inline.PrivateKey.Should().BeNull();

        ((Action)(() => PgpService.ResolveKeys("Partner", [keys.BobPublic], null, null, options))).Should().Throw<PermanentJobException>().WithMessage("*one or the other*");
        ((Action)(() => PgpService.ResolveKeys("Partner", null, null, "pass", options))).Should().Throw<PermanentJobException>();
        ((Action)(() => PgpService.ResolveKeys("Unknown", null, null, null, options))).Should().Throw<PermanentJobException>().WithMessage("*Partner*");
    }

    [Fact]
    public async Task NormalizeArmor_ShouldAcceptKeysWithEscapedLineBreaks()
    {
        var flattened = keys.BobPublic.Replace("\r\n", "\n").Replace("\n", "\\n");

        PgpService.NormalizeArmor(flattened).Should().Contain("\n").And.NotContain("\\n");

        var input = Write("flat.txt", "works");

        await PgpService.EncryptAsync(input, PathOf("flat.txt.pgp"), new PgpKeyMaterial([PgpService.NormalizeArmor(flattened)], null, null), false, true);
        await PgpService.DecryptAsync(PathOf("flat.txt.pgp"), PathOf("flat.out"), BobReads(), false);

        File.ReadAllText(PathOf("flat.out")).Should().Be("works");
    }

    [Theory]
    [InlineData("a.csv.pgp", "a.csv")]
    [InlineData("a.csv.GPG", "a.csv")]
    [InlineData("a.csv.asc", "a.csv")]
    [InlineData("a.csv", "a.csv.out")]
    [InlineData(".pgp", ".pgp.out")]
    public void StripPgpExtension_ShouldDropTheEncryptionSuffix(string name, string expected) => PgpService.StripPgpExtension(name).Should().Be(expected);
}
