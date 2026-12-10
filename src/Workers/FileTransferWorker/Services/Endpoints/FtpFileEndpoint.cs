using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using FluentFTP;
using FluentFTP.Exceptions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Net.Security;

namespace FileTransferWorker.Services.Endpoints;

/// <summary>
/// FTP and FTPS endpoint over FluentFTP. FTPS certificates are validated unless pinned or the worker allows invalid ones.
/// </summary>
public sealed class FtpFileEndpoint(EndpointTarget target, FileTransferWorkerOptions options) : IFileEndpoint
{
    private AsyncFtpClient _client;
    private string _certificateProblem;

    /// <inheritdoc/>
    public string Location { get; } = target.Describe();

    /// <inheritdoc/>
    public bool IsLocal => false;

    /// <inheritdoc/>
    public string BasePath { get; private set; }

    /// <inheritdoc/>
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var config = new FtpConfig
        {
            EncryptionMode = target.Protocol switch
            {
                FileProtocol.Ftps => FtpEncryptionMode.Explicit,
                FileProtocol.FtpsImplicit => FtpEncryptionMode.Implicit,
                _ => FtpEncryptionMode.None
            },
            ConnectTimeout = options.ConnectTimeoutSeconds * 1000,
            DataConnectionConnectTimeout = options.ConnectTimeoutSeconds * 1000,
            ValidateAnyCertificate = false,
        };

        var user = string.IsNullOrEmpty(target.Username) ? "anonymous" : target.Username;
        var password = string.IsNullOrEmpty(target.Username) && string.IsNullOrEmpty(target.Password) ? "anonymous@" : target.Password ?? "";

        _client = new AsyncFtpClient(target.Host, user, password, target.Port, config);
        _client.ValidateCertificate += OnValidateCertificate;

        try
        {
            await _client.Connect(cancellationToken);
        }
        catch (Exception ex) when (_certificateProblem != null)
        {
            throw new PermanentJobException($"The FTPS certificate of {target.Host} was refused: {_certificateProblem}", ex);
        }
        catch (FtpAuthenticationException ex)
        {
            throw new PermanentJobException($"Login of '{user}' on {target.Host} failed: {ex.Message}", ex);
        }

        var home = await _client.GetWorkingDirectory(cancellationToken);

        BasePath = EndpointResolver.GetEffectiveBasePath(target.BasePath, home);
    }

    private void OnValidateCertificate(FluentFTP.Client.BaseClient.BaseFtpClient control, FtpSslValidationEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(target.CertificateFingerprint))
        {
            // A pinned certificate is accepted whatever its chain says, and nothing else is
            e.Accept = EndpointResolver.CertificateMatches(target.CertificateFingerprint, e.Certificate?.GetRawCertData());

            if (!e.Accept)
                _certificateProblem = "its SHA-256 fingerprint does not match CertificateFingerprint.";

            return;
        }

        e.Accept = e.PolicyErrors == SslPolicyErrors.None || options.AllowInvalidCertificates;

        if (!e.Accept)
            _certificateProblem = $"{e.PolicyErrors}. Pin it with CertificateFingerprint, or let the worker accept invalid certificates (FileTransferWorker:AllowInvalidCertificates).";
    }

    /// <inheritdoc/>
    public async Task<RemoteEntry> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        var normalized = RemotePath.Normalize(path);

        if (normalized == "/" || await _client.DirectoryExists(normalized, cancellationToken))
            return new RemoteEntry(RemotePath.GetFileName(normalized), normalized, true, 0, null);

        if (!await _client.FileExists(normalized, cancellationToken))
            return null;

        var size = await _client.GetFileSize(normalized, -1, cancellationToken);
        DateTimeOffset? modified = null;

        try
        {
            var time = await _client.GetModifiedTime(normalized, cancellationToken);

            if (time != DateTime.MinValue)
                modified = new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc));
        }
        catch (FtpCommandException)
        {
            // MDTM is optional
        }

        return new RemoteEntry(RemotePath.GetFileName(normalized), normalized, false, Math.Max(size, 0), modified);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string directory, CancellationToken cancellationToken)
    {
        var parent = RemotePath.Normalize(directory);
        var items = await _client.GetListing(parent, FtpListOption.Modify | FtpListOption.Size, cancellationToken);
        var entries = new List<RemoteEntry>();

        foreach (var item in items)
        {
            if (item.Name is "." or "..")
                continue;

            // Links are reported as files so that a recursive listing never follows one
            var isDirectory = item.Type == FtpObjectType.Directory;
            DateTimeOffset? modified = item.Modified == DateTime.MinValue ? null : new DateTimeOffset(DateTime.SpecifyKind(item.Modified, DateTimeKind.Utc));

            entries.Add(new RemoteEntry(item.Name, parent == "/" ? "/" + item.Name : parent + "/" + item.Name, isDirectory, isDirectory ? 0 : Math.Max(item.Size, 0), modified));
        }

        return entries;
    }

    /// <inheritdoc/>
    public async Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        if (!await _client.DownloadStream(destination, path, 0, null, cancellationToken))
            throw new IOException($"Download of '{path}' from {target.Host} failed.");
    }

    /// <inheritdoc/>
    public async Task UploadAsync(Stream source, string path, CancellationToken cancellationToken)
    {
        var status = await _client.UploadStream(source, path, FtpRemoteExists.Overwrite, false, null, cancellationToken);

        if (status == FtpStatus.Failed)
            throw new IOException($"Upload of '{path}' to {target.Host} failed.");
    }

    /// <inheritdoc/>
    public async Task MoveAsync(string from, string to, bool overwrite, CancellationToken cancellationToken)
    {
        if (overwrite && await _client.FileExists(to, cancellationToken))
            await _client.DeleteFile(to, cancellationToken);

        await _client.Rename(from, to, cancellationToken);
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken cancellationToken) => _client.DeleteFile(path, cancellationToken);

    /// <inheritdoc/>
    public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken) => _client.DeleteDirectory(path, cancellationToken);

    /// <inheritdoc/>
    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken) => _client.CreateDirectory(path, true, cancellationToken);

    /// <inheritdoc/>
    public async Task TrySetModifiedAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        try
        {
            await _client.SetModifiedTime(path, modified.UtcDateTime, cancellationToken);
        }
        catch (FtpCommandException)
        {
            // MFMT is optional
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_client != null)
        {
            try
            {
                if (_client.IsConnected)
                    await _client.Disconnect(CancellationToken.None);
            }
            catch (Exception)
            {
                // The connection may already be gone
            }

            await _client.DisposeAsync();
        }
    }
}
