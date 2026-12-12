using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using PgpCore;

namespace FileTransferWorker.Services;

/// <summary>
/// The keys a PGP job uses.
/// </summary>
public sealed record PgpKeyMaterial(IReadOnlyList<string> PublicKeys, string PrivateKey, string Passphrase);

/// <summary>
/// Encrypts, decrypts, signs and verifies files with PgpCore.
/// </summary>
public static class PgpService
{
    /// <summary>
    /// Combines a named key of the worker with keys given in job data. A named key and inline keys cannot be mixed.
    /// </summary>
    /// <exception cref="PermanentJobException">Unknown key name, or both a name and inline keys.</exception>
    public static PgpKeyMaterial ResolveKeys(string keyName, IEnumerable<string> inlinePublicKeys, string inlinePrivateKey, string inlinePassphrase, FileTransferWorkerOptions options)
    {
        var publicKeys = inlinePublicKeys?.Where(k => !string.IsNullOrWhiteSpace(k)).Select(NormalizeArmor).ToList() ?? [];

        if (string.IsNullOrWhiteSpace(keyName))
            return new PgpKeyMaterial(publicKeys, NullIfBlank(NormalizeArmor(inlinePrivateKey)), inlinePassphrase);

        var match = (options.PgpKeys ?? []).FirstOrDefault(k => string.Equals(k.Key, keyName.Trim(), StringComparison.OrdinalIgnoreCase));

        if (match.Value == null)
            throw new PermanentJobException($"PGP key '{keyName}' is not configured. Available: {string.Join(", ", (options.PgpKeys ?? []).Keys)}");

        if (publicKeys.Count > 0 || !string.IsNullOrWhiteSpace(inlinePrivateKey) || !string.IsNullOrEmpty(inlinePassphrase))
            throw new PermanentJobException($"Job data selects PGP key '{match.Key}' and also gives keys or a passphrase. Use one or the other.");

        var key = match.Value;
        var configuredPublic = NullIfBlank(NormalizeArmor(key.PublicKey)) ?? ReadKeyFile(key.PublicKeyFile);
        var configuredPrivate = NullIfBlank(NormalizeArmor(key.PrivateKey)) ?? ReadKeyFile(key.PrivateKeyFile);

        return new PgpKeyMaterial(configuredPublic == null ? [] : [configuredPublic], configuredPrivate, key.Passphrase);
    }

    /// <summary>
    /// Encrypts a file for the public keys, and signs it when <paramref name="sign"/> is true.
    /// </summary>
    public static async Task EncryptAsync(string inputPath, string outputPath, PgpKeyMaterial keys, bool sign, bool armor)
    {
        if (keys.PublicKeys.Count == 0)
            throw new PermanentJobException("Encrypting needs at least one public key.");

        if (sign && keys.PrivateKey == null)
            throw new PermanentJobException("Signing needs a private key.");

        var encryptionKeys = CreateKeys(() => sign
            ? new EncryptionKeys(keys.PublicKeys, keys.PrivateKey, keys.Passphrase ?? "")
            : new EncryptionKeys(keys.PublicKeys));

        using var pgp = new PGP(encryptionKeys);

        await WithOutputAsync(outputPath, async temporary =>
        {
            try
            {
                if (sign)
                    await pgp.EncryptAndSignAsync(new FileInfo(inputPath), new FileInfo(temporary), armor, true, Path.GetFileName(inputPath));
                else
                    await pgp.EncryptAsync(new FileInfo(inputPath), new FileInfo(temporary), armor, true, Path.GetFileName(inputPath));
            }
            catch (Exception ex) when (ex is InvalidKeyMaterialException or Org.BouncyCastle.Bcpg.OpenPgp.PgpException)
            {
                throw new PermanentJobException($"'{Path.GetFileName(inputPath)}' could not be encrypted{(sign ? " and signed" : "")}: {ex.Message}", ex);
            }
        });
    }

    /// <summary>
    /// Decrypts a file. With <paramref name="verify"/>, the file must also carry a valid signature by one of the public keys.
    /// </summary>
    public static async Task DecryptAsync(string inputPath, string outputPath, PgpKeyMaterial keys, bool verify)
    {
        if (keys.PrivateKey == null)
            throw new PermanentJobException("Decrypting needs a private key.");

        if (verify && keys.PublicKeys.Count == 0)
            throw new PermanentJobException("Verifying the signature needs the sender's public key.");

        var encryptionKeys = CreateKeys(() => verify
            ? new EncryptionKeys(keys.PublicKeys, keys.PrivateKey, keys.Passphrase ?? "")
            : new EncryptionKeys(keys.PrivateKey, keys.Passphrase ?? ""));

        using var pgp = new PGP(encryptionKeys);

        await WithOutputAsync(outputPath, async temporary =>
        {
            try
            {
                if (verify)
                    await pgp.DecryptAndVerifyAsync(new FileInfo(inputPath), new FileInfo(temporary));
                else
                    await pgp.DecryptAsync(new FileInfo(inputPath), new FileInfo(temporary));
            }
            catch (Exception ex) when (ex is InvalidKeyMaterialException or Org.BouncyCastle.Bcpg.OpenPgp.PgpException or ArgumentException or InvalidOperationException)
            {
                throw new PermanentJobException($"'{Path.GetFileName(inputPath)}' could not be decrypted{(verify ? " and verified" : "")}: {ex.Message}", ex);
            }
        });
    }

    /// <summary>
    /// Signs a file.
    /// </summary>
    public static async Task SignAsync(string inputPath, string outputPath, PgpKeyMaterial keys, PgpSignatureMode mode, bool armor)
    {
        if (keys.PrivateKey == null)
            throw new PermanentJobException("Signing needs a private key.");

        using var pgp = new PGP(CreateKeys(() => new EncryptionKeys(keys.PrivateKey, keys.Passphrase ?? "")));

        await WithOutputAsync(outputPath, async temporary =>
        {
            try
            {
                switch (mode)
                {
                    case PgpSignatureMode.Detached:
                        await pgp.SignDetachedAsync(new FileInfo(inputPath), new FileInfo(temporary), armor);
                        break;

                    case PgpSignatureMode.Clear:
                        await pgp.ClearSignAsync(new FileInfo(inputPath), new FileInfo(temporary));
                        break;

                    default:
                        await pgp.SignAsync(new FileInfo(inputPath), new FileInfo(temporary), armor, Path.GetFileName(inputPath));
                        break;
                }
            }
            catch (Exception ex) when (ex is InvalidKeyMaterialException or Org.BouncyCastle.Bcpg.OpenPgp.PgpException)
            {
                throw new PermanentJobException($"'{Path.GetFileName(inputPath)}' could not be signed: {ex.Message}", ex);
            }
        });
    }

    /// <summary>
    /// Verifies a signature.
    /// </summary>
    /// <param name="inputPath">The signed file (attached or clear), or the content of a detached signature.</param>
    /// <param name="signaturePath">Detached: the signature file.</param>
    /// <param name="contentOutputPath">Attached: where to write the signed content, or null.</param>
    /// <param name="keys">Keys with the signer's public key.</param>
    /// <param name="mode">Kind of signature.</param>
    public static async Task<bool> VerifyAsync(string inputPath, string signaturePath, string contentOutputPath, PgpKeyMaterial keys, PgpSignatureMode mode)
    {
        if (keys.PublicKeys.Count == 0)
            throw new PermanentJobException("Verifying needs the signer's public key.");

        using var pgp = new PGP(CreateKeys(() => new EncryptionKeys(keys.PublicKeys)));

        try
        {
            switch (mode)
            {
                case PgpSignatureMode.Detached:
                    return await pgp.VerifyDetachedAsync(new FileInfo(inputPath), new FileInfo(signaturePath));

                case PgpSignatureMode.Clear:
                    return await pgp.VerifyClearAsync(new FileInfo(inputPath));

                default:
                    if (contentOutputPath == null)
                        return await pgp.VerifyAsync(new FileInfo(inputPath));

                    var verified = false;

                    await WithOutputAsync(contentOutputPath, async temporary => verified = await pgp.VerifyAsync(new FileInfo(inputPath), new FileInfo(temporary)));

                    if (!verified && File.Exists(contentOutputPath))
                        File.Delete(contentOutputPath);

                    return verified;
            }
        }
        catch (Exception ex) when (ex is Org.BouncyCastle.Bcpg.OpenPgp.PgpException or IOException && ex is not FileNotFoundException)
        {
            // A damaged or foreign signature is an invalid one, not an error of the job
            return false;
        }
    }

    /// <summary>
    /// Name of the decrypted or extracted file: the input name without .pgp, .gpg or .asc, else with .out added.
    /// </summary>
    public static string StripPgpExtension(string fileName)
    {
        foreach (var extension in new[] { ".pgp", ".gpg", ".asc" })
        {
            if (fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase) && fileName.Length > extension.Length)
                return fileName[..^extension.Length];
        }

        return fileName + ".out";
    }

    /// <summary>
    /// Keys pasted into JSON often arrive with literal <c>\n</c> instead of line breaks.
    /// </summary>
    public static string NormalizeArmor(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return key;

        return key.Contains('\n') ? key.Trim() + "\n" : key.Replace("\\n", "\n").Trim() + "\n";
    }

    /// <summary>
    /// Parses the keys. Key material that is not a PGP key, or a private key the passphrase does not open, will not
    /// get better on a retry, so it fails the job permanently.
    /// </summary>
    private static EncryptionKeys CreateKeys(Func<EncryptionKeys> create)
    {
        try
        {
            return create();
        }
        catch (Exception ex) when (ex is InvalidKeyMaterialException or Org.BouncyCastle.Bcpg.OpenPgp.PgpException or ArgumentException
                                       || (ex is IOException && ex is not FileNotFoundException and not DirectoryNotFoundException))
        {
            throw new PermanentJobException($"The PGP key material is not valid: {ex.Message}", ex);
        }
    }

    private static string ReadKeyFile(string path) => string.IsNullOrWhiteSpace(path) ? null : File.ReadAllText(path);

    private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static async Task WithOutputAsync(string outputPath, Func<string, Task> write)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);

        var temporary = outputPath + "." + Guid.NewGuid().ToString("N")[..8] + ".part";

        try
        {
            await write(temporary);

            File.Move(temporary, outputPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
