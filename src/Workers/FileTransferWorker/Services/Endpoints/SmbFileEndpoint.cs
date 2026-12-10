using FileTransferWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SMBLibrary;
using SMBLibrary.Client;
using FileAttributes = SMBLibrary.FileAttributes;

namespace FileTransferWorker.Services.Endpoints;

/// <summary>
/// SMB 2/3 share endpoint over SMBLibrary. SMBLibrary is synchronous, so the calls block the job's thread; one endpoint is
/// used by one job at a time.
/// </summary>
public sealed class SmbFileEndpoint(EndpointTarget target, FileTransferWorkerOptions options) : IFileEndpoint
{
    private SMB2Client _client;
    private ISMBFileStore _store;

    /// <inheritdoc/>
    public string Location { get; } = target.Describe();

    /// <inheritdoc/>
    public bool IsLocal => false;

    /// <inheritdoc/>
    public string BasePath { get; private set; }

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        _client = new SMB2Client();

        var connect = Task.Run(() => _client.Connect(target.Host, SMBTransportType.DirectTCPTransport), cancellationToken);

        if (!connect.Wait(TimeSpan.FromSeconds(options.ConnectTimeoutSeconds), cancellationToken))
            throw new TimeoutException($"Connecting to {target.Host}:445 timed out after {options.ConnectTimeoutSeconds} s.");

        if (!connect.Result)
            throw new IOException($"Could not connect to the SMB server {target.Host}:445.");

        var status = _client.Login(target.Domain ?? "", target.Username ?? "", target.Password ?? "");

        if (status != NTStatus.STATUS_SUCCESS)
            throw new PermanentJobException($"Login of '{target.Username}' on {target.Host} failed: {status}");

        _store = _client.TreeConnect(target.Share, out status);

        if (status != NTStatus.STATUS_SUCCESS)
            throw new PermanentJobException($"Share '{target.Share}' on {target.Host} could not be opened: {status}");

        BasePath = EndpointResolver.GetEffectiveBasePath(target.BasePath, "/");

        return Task.CompletedTask;
    }

    /// <summary>
    /// SMB paths are relative to the share, with backslashes.
    /// </summary>
    public static string ToSharePath(string path) => RemotePath.Normalize(path).TrimStart('/').Replace('/', '\\');

    /// <inheritdoc/>
    public Task<RemoteEntry> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        var normalized = RemotePath.Normalize(path);
        var status = _store.CreateFile(out var handle, out _, ToSharePath(normalized), (AccessMask)FileAccessMask.FILE_READ_ATTRIBUTES | AccessMask.SYNCHRONIZE,
                                       FileAttributes.Normal, ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN,
                                       CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);

        if (status is NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND or NTStatus.STATUS_NO_SUCH_FILE)
            return Task.FromResult<RemoteEntry>(null);

        Ensure(status, "open", normalized);

        try
        {
            Ensure(_store.GetFileInformation(out var information, handle, FileInformationClass.FileNetworkOpenInformation), "read", normalized);

            var info = (FileNetworkOpenInformation)information;
            var isDirectory = (info.FileAttributes & FileAttributes.Directory) != 0;
            DateTimeOffset? modified = info.LastWriteTime is { } time ? new DateTimeOffset(DateTime.SpecifyKind(time, DateTimeKind.Utc)) : null;

            return Task.FromResult(new RemoteEntry(RemotePath.GetFileName(normalized), normalized, isDirectory, isDirectory ? 0 : info.EndOfFile, modified));
        }
        finally
        {
            _store.CloseFile(handle);
        }
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string directory, CancellationToken cancellationToken)
    {
        var parent = RemotePath.Normalize(directory);

        Ensure(_store.CreateFile(out var handle, out _, ToSharePath(parent), AccessMask.GENERIC_READ, FileAttributes.Directory,
                                 ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN, CreateOptions.FILE_DIRECTORY_FILE, null), "open", parent);

        var entries = new List<RemoteEntry>();

        try
        {
            var status = _store.QueryDirectory(out var items, handle, "*", FileInformationClass.FileDirectoryInformation);

            if (status != NTStatus.STATUS_NO_MORE_FILES)
                Ensure(status, "list", parent);

            foreach (var item in items?.OfType<FileDirectoryInformation>() ?? [])
            {
                if (item.FileName is "." or "..")
                    continue;

                // Reparse points (links, junctions) are reported as files so that a recursive listing never follows one
                var isDirectory = (item.FileAttributes & FileAttributes.Directory) != 0 && (item.FileAttributes & FileAttributes.ReparsePoint) == 0;

                entries.Add(new RemoteEntry(item.FileName,
                                            parent == "/" ? "/" + item.FileName : parent + "/" + item.FileName,
                                            isDirectory,
                                            isDirectory ? 0 : item.EndOfFile,
                                            new DateTimeOffset(DateTime.SpecifyKind(item.LastWriteTime, DateTimeKind.Utc))));
            }
        }
        finally
        {
            _store.CloseFile(handle);
        }

        return Task.FromResult<IReadOnlyList<RemoteEntry>>(entries);
    }

    /// <inheritdoc/>
    public async Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        Ensure(_store.CreateFile(out var handle, out _, ToSharePath(path), AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                                 ShareAccess.Read, CreateDisposition.FILE_OPEN, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), "open", path);

        try
        {
            long offset = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var status = _store.ReadFile(out var data, handle, offset, (int)_client.MaxReadSize);

                if (status == NTStatus.STATUS_END_OF_FILE || data == null || data.Length == 0)
                    break;

                Ensure(status, "read", path);

                await destination.WriteAsync(data, cancellationToken);
                offset += data.Length;
            }
        }
        finally
        {
            _store.CloseFile(handle);
        }
    }

    /// <inheritdoc/>
    public async Task UploadAsync(Stream source, string path, CancellationToken cancellationToken)
    {
        Ensure(_store.CreateFile(out var handle, out _, ToSharePath(path), AccessMask.GENERIC_WRITE | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                                 ShareAccess.None, CreateDisposition.FILE_OVERWRITE_IF, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), "create", path);

        try
        {
            var buffer = new byte[(int)Math.Min(_client.MaxWriteSize, 1024 * 1024)];
            long offset = 0;
            int read;

            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                var chunk = read == buffer.Length ? buffer : buffer[..read];

                Ensure(_store.WriteFile(out var written, handle, offset, chunk), "write", path);

                if (written != read)
                    throw new IOException($"Short write to '{path}' on {target.Host}.");

                offset += read;
            }
        }
        finally
        {
            _store.CloseFile(handle);
        }
    }

    /// <inheritdoc/>
    public Task MoveAsync(string from, string to, bool overwrite, CancellationToken cancellationToken)
    {
        Ensure(_store.CreateFile(out var handle, out _, ToSharePath(from), AccessMask.DELETE | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                                 ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN, CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), "open", from);

        try
        {
            Ensure(_store.SetFileInformation(handle, new FileRenameInformationType2 { FileName = ToSharePath(to), ReplaceIfExists = overwrite }), "rename", from);
        }
        finally
        {
            _store.CloseFile(handle);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken cancellationToken) => Delete(path, CreateOptions.FILE_NON_DIRECTORY_FILE);

    /// <inheritdoc/>
    public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken) => Delete(path, CreateOptions.FILE_DIRECTORY_FILE);

    private Task Delete(string path, CreateOptions kind)
    {
        Ensure(_store.CreateFile(out var handle, out _, ToSharePath(path), AccessMask.DELETE | AccessMask.SYNCHRONIZE, FileAttributes.Normal,
                                 ShareAccess.Read | ShareAccess.Write | ShareAccess.Delete, CreateDisposition.FILE_OPEN, kind | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null), "open", path);

        try
        {
            Ensure(_store.SetFileInformation(handle, new FileDispositionInformation { DeletePending = true }), "delete", path);
        }
        finally
        {
            _store.CloseFile(handle);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var current = "";

        foreach (var segment in RemotePath.Normalize(path).Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current.Length == 0 ? segment : current + "\\" + segment;

            var status = _store.CreateFile(out var handle, out _, current, AccessMask.GENERIC_READ | AccessMask.SYNCHRONIZE, FileAttributes.Directory,
                                           ShareAccess.Read | ShareAccess.Write, CreateDisposition.FILE_OPEN_IF, CreateOptions.FILE_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT, null);

            Ensure(status, "create folder", current);
            _store.CloseFile(handle);
        }

        return Task.CompletedTask;
    }

    private void Ensure(NTStatus status, string action, string path)
    {
        if (status == NTStatus.STATUS_SUCCESS)
            return;

        var message = $"SMB could not {action} '{path}' on {target.Host}/{target.Share}: {status}";

        // Missing paths and access problems do not go away by retrying
        if (status is NTStatus.STATUS_ACCESS_DENIED or NTStatus.STATUS_OBJECT_NAME_NOT_FOUND or NTStatus.STATUS_OBJECT_PATH_NOT_FOUND
            or NTStatus.STATUS_NO_SUCH_FILE or NTStatus.STATUS_OBJECT_NAME_COLLISION or NTStatus.STATUS_OBJECT_NAME_INVALID or NTStatus.STATUS_BAD_NETWORK_NAME)
            throw new PermanentJobException(message);

        throw new IOException(message);
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        try
        {
            _store?.Disconnect();
            _client?.Logoff();
            _client?.Disconnect();
        }
        catch (Exception)
        {
            // The connection may already be gone
        }

        return ValueTask.CompletedTask;
    }
}
