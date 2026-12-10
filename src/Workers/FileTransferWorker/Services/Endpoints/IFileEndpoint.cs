namespace FileTransferWorker.Services.Endpoints;

/// <summary>
/// A place files are read from and written to. Every path is a normalized absolute endpoint path (<c>/a/b.txt</c>);
/// <see cref="BasePath"/> is applied by the caller.
/// </summary>
public interface IFileEndpoint : IAsyncDisposable
{
    /// <summary>
    /// Where the endpoint is, for logs and results; never holds credentials.
    /// </summary>
    string Location { get; }

    /// <summary>
    /// Whether this is the workspace on the worker's disk.
    /// </summary>
    bool IsLocal { get; }

    /// <summary>
    /// Folder that job paths are relative to, known after <see cref="ConnectAsync"/>.
    /// </summary>
    string BasePath { get; }

    /// <summary>
    /// Connects and logs in.
    /// </summary>
    Task ConnectAsync(CancellationToken cancellationToken);

    /// <summary>
    /// The file or folder at <paramref name="path"/>, or null when there is none.
    /// </summary>
    Task<RemoteEntry> GetEntryAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// The files and folders directly in <paramref name="directory"/>.
    /// </summary>
    Task<IReadOnlyList<RemoteEntry>> ListAsync(string directory, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the content of the file at <paramref name="path"/> to <paramref name="destination"/>.
    /// </summary>
    Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken);

    /// <summary>
    /// Writes <paramref name="source"/> to <paramref name="path"/>, replacing a file that is there. The parent folder must exist.
    /// </summary>
    Task UploadAsync(Stream source, string path, CancellationToken cancellationToken);

    /// <summary>
    /// Moves or renames a file or folder. When <paramref name="overwrite"/> is true an existing target file is replaced.
    /// </summary>
    Task MoveAsync(string from, string to, bool overwrite, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes a file.
    /// </summary>
    Task DeleteFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes an empty folder.
    /// </summary>
    Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Creates a folder and its missing parents.
    /// </summary>
    Task CreateDirectoryAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// Sets the modification time of a file where the endpoint can; otherwise does nothing.
    /// </summary>
    Task TrySetModifiedAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken) => Task.CompletedTask;
}
