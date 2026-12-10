using FileTransferWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Renci.SshNet;
using Renci.SshNet.Common;
using Renci.SshNet.Sftp;
using System.Text;

namespace FileTransferWorker.Services.Endpoints;

/// <summary>
/// SFTP endpoint over SSH.NET, with host key verification.
/// </summary>
public sealed class SftpFileEndpoint(EndpointTarget target, FileTransferWorkerOptions options) : IFileEndpoint
{
    private SftpClient _client;

    /// <inheritdoc/>
    public string Location { get; } = target.Describe();

    /// <inheritdoc/>
    public bool IsLocal => false;

    /// <inheritdoc/>
    public string BasePath { get; private set; }

    /// <summary>
    /// Fingerprint the server sent, for logs.
    /// </summary>
    public string ReceivedFingerprint { get; private set; }

    /// <inheritdoc/>
    public async Task ConnectAsync(CancellationToken cancellationToken)
    {
        var connectionInfo = new ConnectionInfo(target.Host, target.Port, target.Username, [.. CreateAuthenticationMethods()])
        {
            Timeout = TimeSpan.FromSeconds(options.ConnectTimeoutSeconds),
        };

        _client = new SftpClient(connectionInfo);

        var rejected = false;

        _client.HostKeyReceived += (_, e) =>
        {
            ReceivedFingerprint = HostKeyVerifier.Format(e.FingerPrintSHA256);

            e.CanTrust = string.IsNullOrWhiteSpace(target.HostKeyFingerprint)
                ? options.AllowUnknownHostKeys
                : HostKeyVerifier.Matches(target.HostKeyFingerprint, e.FingerPrintSHA256, e.FingerPrint);

            rejected = !e.CanTrust;
        };

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds));

        try
        {
            await _client.ConnectAsync(timeout.Token);
        }
        catch (Exception ex) when (rejected)
        {
            throw new PermanentJobException($"Host key of {target.Host} ({ReceivedFingerprint}) does not match the expected fingerprint. The connection was refused.", ex);
        }
        catch (SshAuthenticationException ex)
        {
            throw new PermanentJobException($"Authentication of '{target.Username}' on {target.Host} failed: {ex.Message}", ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"Connecting to {target.Host}:{target.Port} timed out after {options.ConnectTimeoutSeconds} s.", ex);
        }

        BasePath = EndpointResolver.GetEffectiveBasePath(target.BasePath, _client.WorkingDirectory);
    }

    private IEnumerable<AuthenticationMethod> CreateAuthenticationMethods()
    {
        PrivateKeyFile keyFile = null;
        var passphrase = string.IsNullOrEmpty(target.PrivateKeyPassphrase) ? null : target.PrivateKeyPassphrase;

        try
        {
            if (!string.IsNullOrEmpty(target.PrivateKey))
            {
                var keyText = target.PrivateKey.Contains('\n') ? target.PrivateKey : target.PrivateKey.Replace("\\n", "\n");

                keyFile = new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(keyText.Trim() + "\n")), passphrase);
            }
            else if (!string.IsNullOrEmpty(target.PrivateKeyFile))
            {
                keyFile = new PrivateKeyFile(target.PrivateKeyFile, passphrase);
            }
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or IOException)
        {
            throw new PermanentJobException($"The private key could not be read: {ex.Message}", ex);
        }

        if (keyFile != null)
            yield return new PrivateKeyAuthenticationMethod(target.Username, keyFile);

        if (!string.IsNullOrEmpty(target.Password))
        {
            yield return new PasswordAuthenticationMethod(target.Username, target.Password);

            var keyboard = new KeyboardInteractiveAuthenticationMethod(target.Username);

            keyboard.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                {
                    if (prompt.Request.Contains("password", StringComparison.OrdinalIgnoreCase))
                        prompt.Response = target.Password;
                }
            };

            yield return keyboard;
        }
    }

    /// <inheritdoc/>
    public async Task<RemoteEntry> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var file = await _client.GetAsync(path, cancellationToken);

            return ToEntry(file, RemotePath.Normalize(path));
        }
        catch (SftpPathNotFoundException)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RemoteEntry>> ListAsync(string directory, CancellationToken cancellationToken)
    {
        var parent = RemotePath.Normalize(directory);
        var entries = new List<RemoteEntry>();

        await foreach (var file in _client.ListDirectoryAsync(parent, cancellationToken))
        {
            if (file.Name is "." or "..")
                continue;

            entries.Add(ToEntry(file, parent == "/" ? "/" + file.Name : parent + "/" + file.Name));
        }

        return entries;
    }

    // A link is reported as a file, so a recursive listing never follows a link to a folder (which could loop)
    private static RemoteEntry ToEntry(ISftpFile file, string path)
        => new(file.Name, path, file.IsDirectory && !file.IsSymbolicLink, file.IsDirectory ? 0 : file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero));

    /// <inheritdoc/>
    public Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken) => _client.DownloadFileAsync(path, destination, cancellationToken);

    /// <inheritdoc/>
    public Task UploadAsync(Stream source, string path, CancellationToken cancellationToken) => _client.UploadFileAsync(source, path, true, null, cancellationToken);

    /// <inheritdoc/>
    public async Task MoveAsync(string from, string to, bool overwrite, CancellationToken cancellationToken)
    {
        // SFTP v3 rename refuses an existing target, so it is removed first
        if (overwrite && await GetEntryAsync(to, cancellationToken) is { IsDirectory: false })
            await _client.DeleteFileAsync(to, cancellationToken);

        await _client.RenameFileAsync(from, to, cancellationToken);
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken cancellationToken) => _client.DeleteFileAsync(path, cancellationToken);

    /// <inheritdoc/>
    public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken) => _client.DeleteDirectoryAsync(path, cancellationToken);

    /// <inheritdoc/>
    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var current = "";

        foreach (var segment in RemotePath.Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current += "/" + segment;

            if (!await _client.ExistsAsync(current, cancellationToken))
                await _client.CreateDirectoryAsync(current, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task TrySetModifiedAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        try
        {
            var attributes = await _client.GetAttributesAsync(path, cancellationToken);
            attributes.LastWriteTimeUtc = modified.UtcDateTime;
            _client.SetAttributes(path, attributes);
        }
        catch (SshException)
        {
            // Not every server lets the time be set; the file is there either way
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        if (_client != null)
        {
            if (_client.IsConnected)
                _client.Disconnect();

            _client.Dispose();
        }

        return ValueTask.CompletedTask;
    }
}
