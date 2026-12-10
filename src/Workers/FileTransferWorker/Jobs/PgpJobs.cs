using FileTransferWorker.Options;
using FileTransferWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Jobs;

/// <summary>
/// The shared part of the PGP jobs: select the input files and work out where each output goes.
/// </summary>
internal static class PgpJob
{
    public static async Task<List<SelectedFile>> SelectAsync<TData>(JobScope<TData> scope, Func<RemoteEntry, bool> include = null) where TData : PgpJobDataBase
    {
        if (string.IsNullOrWhiteSpace(scope.Data.Path))
            throw new PermanentJobException("Path is required.");

        var selection = await FileOperations.SelectAsync(scope.Workspace, FileOperations.Resolve(scope.Workspace, scope.Data.Path), scope.Data.Pattern, false, false, scope.Options.MaxListEntries, scope.CancellationToken);
        var files = selection.Files.Where(f => include?.Invoke(f.Entry) ?? true).ToList();

        FileOperations.EnsureWithinLimit(selection with { Files = files }, scope.Options);

        if (files.Count == 0)
            throw new PermanentJobException("No file matches.");

        return files;
    }

    /// <summary>
    /// Workspace path of an output file named <paramref name="outputName"/>: in OutputPath, or next to the input.
    /// </summary>
    public static string OutputPath<TData>(JobScope<TData> scope, RemoteEntry input, string outputName) where TData : PgpJobDataBase
    {
        var folder = string.IsNullOrWhiteSpace(scope.Data.OutputPath) ? RemotePath.GetParent(input.Path) : FileOperations.Resolve(scope.Workspace, scope.Data.OutputPath);
        var output = RemotePath.Combine(folder, outputName);

        if (output == input.Path)
            throw new PermanentJobException($"The output of '{input.Name}' would replace it. Set OutputPath.");

        return output;
    }

    public static async Task AddOutputAsync<TData>(JobScope<TData> scope, FileJobResult result, RemoteEntry input, string output) where TData : PgpJobDataBase
    {
        var workspace = scope.Workspace;

        result.Files.Add(FileOperations.ToResult(workspace, await workspace.GetEntryAsync(output, scope.CancellationToken), FileOperations.ToResultPath(workspace, input.Path)));

        scope.Context.LogInformation($"{FileOperations.ToResultPath(workspace, input.Path)} -> {FileOperations.ToResultPath(workspace, output)}");

        if (scope.Data.DeleteSource)
        {
            await workspace.DeleteFileAsync(input.Path, scope.CancellationToken);
            result.Deleted.Add(FileOperations.ToResultPath(workspace, input.Path));
        }
    }
}

/// <summary>
/// Encrypts workspace files for one or more recipients, optionally signing them (Kestra crypto.openpgp.Encrypt).
/// </summary>
public class PgpEncryptJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<PgpEncryptJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<PgpEncryptJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var keys = PgpService.ResolveKeys(data.Key, data.PublicKeys, data.PrivateKey, data.Passphrase, scope.Options);
        var extension = string.IsNullOrWhiteSpace(data.OutputExtension) ? ".pgp" : (data.OutputExtension.StartsWith('.') ? data.OutputExtension : "." + data.OutputExtension);
        var result = scope.NewResult(scope.Workspace);

        foreach (var file in await PgpJob.SelectAsync(scope))
        {
            var output = PgpJob.OutputPath(scope, file.Entry, file.Entry.Name + extension);

            await PgpService.EncryptAsync(scope.Workspace.ToFullPath(file.Entry.Path), scope.Workspace.ToFullPath(output), keys, data.Sign, data.Armor);
            await PgpJob.AddOutputAsync(scope, result, file.Entry, output);
        }

        return FileOperations.Complete(result);
    }
}

/// <summary>
/// Decrypts workspace files, optionally requiring a valid signature (Kestra crypto.openpgp.Decrypt).
/// </summary>
public class PgpDecryptJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<PgpDecryptJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<PgpDecryptJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var publicKeys = string.IsNullOrWhiteSpace(data.SenderPublicKey) ? null : new[] { data.SenderPublicKey };

        // A configured key gives the private key; the sender's public key can still come from job data
        var usesConfiguredKey = !string.IsNullOrWhiteSpace(data.Key);
        var keys = PgpService.ResolveKeys(data.Key, usesConfiguredKey ? null : publicKeys, data.PrivateKey, data.Passphrase, scope.Options);

        if (usesConfiguredKey && publicKeys != null)
            keys = keys with { PublicKeys = [PgpService.NormalizeArmor(data.SenderPublicKey)] };

        var result = scope.NewResult(scope.Workspace);

        foreach (var file in await PgpJob.SelectAsync(scope))
        {
            var output = PgpJob.OutputPath(scope, file.Entry, PgpService.StripPgpExtension(file.Entry.Name));

            await PgpService.DecryptAsync(scope.Workspace.ToFullPath(file.Entry.Path), scope.Workspace.ToFullPath(output), keys, data.VerifySignature);
            await PgpJob.AddOutputAsync(scope, result, file.Entry, output);
        }

        return FileOperations.Complete(result);
    }
}

/// <summary>
/// Signs workspace files: attached, detached or clear-signed (Kestra crypto.openpgp.Sign).
/// </summary>
public class PgpSignJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<PgpSignJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<PgpSignJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var keys = PgpService.ResolveKeys(data.Key, null, data.PrivateKey, data.Passphrase, scope.Options);
        var result = scope.NewResult(scope.Workspace);

        var extension = data.Mode switch
        {
            PgpSignatureMode.Detached => data.Armor ? ".asc" : ".sig",
            PgpSignatureMode.Clear => ".asc",
            _ => data.Armor ? ".asc" : ".pgp"
        };

        foreach (var file in await PgpJob.SelectAsync(scope))
        {
            var output = PgpJob.OutputPath(scope, file.Entry, file.Entry.Name + extension);

            await PgpService.SignAsync(scope.Workspace.ToFullPath(file.Entry.Path), scope.Workspace.ToFullPath(output), keys, data.Mode, data.Armor);
            await PgpJob.AddOutputAsync(scope, result, file.Entry, output);
        }

        return FileOperations.Complete(result);
    }
}

/// <summary>
/// Verifies signatures of workspace files (Kestra crypto.openpgp.Verify).
/// </summary>
public class PgpVerifyJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<PgpVerifyJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<PgpVerifyJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var ct = scope.CancellationToken;
        var workspace = scope.Workspace;
        var keys = PgpService.ResolveKeys(data.Key, string.IsNullOrWhiteSpace(data.PublicKey) ? null : [data.PublicKey], null, null, scope.Options);
        var signatureExtension = string.IsNullOrWhiteSpace(data.SignatureExtension) ? ".sig" : (data.SignatureExtension.StartsWith('.') ? data.SignatureExtension : "." + data.SignatureExtension);
        var result = scope.NewResult(workspace);
        var invalid = new List<string>();

        // A folder of files and their detached signatures: the signatures are not files to verify
        var files = await PgpJob.SelectAsync(scope, e => data.Mode != PgpSignatureMode.Detached || !e.Name.EndsWith(signatureExtension, StringComparison.OrdinalIgnoreCase));

        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();

            var input = workspace.ToFullPath(file.Entry.Path);
            string signature = null;
            string contentOutput = null;

            if (data.Mode == PgpSignatureMode.Detached)
            {
                var signaturePath = file.Entry.Path + signatureExtension;

                if (await workspace.GetEntryAsync(signaturePath, ct) == null)
                {
                    invalid.Add(file.Entry.Name);
                    result.Skipped.Add(new SkippedFile { Path = FileOperations.ToResultPath(workspace, file.Entry.Path), Reason = $"No signature file {RemotePath.GetFileName(signaturePath)}." });
                    context.LogWarning($"{file.Entry.Name}: signature file {RemotePath.GetFileName(signaturePath)} not found");
                    continue;
                }

                signature = workspace.ToFullPath(signaturePath);
            }
            else if (data.Mode == PgpSignatureMode.Attached && data.ExtractContent)
            {
                contentOutput = PgpJob.OutputPath(scope, file.Entry, PgpService.StripPgpExtension(file.Entry.Name));
            }

            var verified = await PgpService.VerifyAsync(input, signature, contentOutput == null ? null : workspace.ToFullPath(contentOutput), keys, data.Mode);

            if (!verified)
                invalid.Add(file.Entry.Name);

            context.Log(verified ? Microsoft.Extensions.Logging.LogLevel.Information : Microsoft.Extensions.Logging.LogLevel.Warning,
                        $"{FileOperations.ToResultPath(workspace, file.Entry.Path)}: signature {(verified ? "valid" : "NOT valid")}");

            var entry = verified && contentOutput != null
                ? FileOperations.ToResult(workspace, await workspace.GetEntryAsync(contentOutput, ct), FileOperations.ToResultPath(workspace, file.Entry.Path))
                : FileOperations.ToResult(workspace, file.Entry);

            entry.Verified = verified;
            result.Files.Add(entry);

            if (verified && data.DeleteSource)
            {
                await workspace.DeleteFileAsync(file.Entry.Path, ct);
                result.Deleted.Add(FileOperations.ToResultPath(workspace, file.Entry.Path));
            }
        }

        if (invalid.Count > 0 && data.FailOnInvalid)
            throw new PermanentJobException($"Signature not valid or missing for {invalid.Count} file(s): {string.Join(", ", invalid.Take(10))}{(invalid.Count > 10 ? ", ..." : "")}");

        return FileOperations.Complete(result);
    }
}
