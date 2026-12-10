namespace Milvaion.Application.GitSync;

/// <summary>
/// Where a repository is and how to sign in to it. <see cref="Credential"/> is the access token or the private SSH key.
/// </summary>
public sealed record GitRemote(string Url, string Branch, GitAuthKind AuthKind, string Credential, string TokenUserName)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Url} ({Branch})";
}

/// <summary>
/// A local working copy of a branch, deleted when disposed.
/// </summary>
public sealed class GitWorkspace(string directory, string head, Action cleanup) : IDisposable
{
    /// <summary>The working directory.</summary>
    public string Directory { get; } = directory;

    /// <summary>The commit checked out; null when the branch does not exist yet.</summary>
    public string Head { get; set; } = head;

    /// <inheritdoc/>
    public void Dispose() => cleanup?.Invoke();
}

/// <summary>
/// A Git operation failed. The message never contains the credential.
/// </summary>
public sealed class GitOperationException(string message, Exception inner = null) : Exception(message, inner);

/// <summary>
/// Reads and writes branches of remote repositories.
/// </summary>
public interface IGitClient
{
    /// <summary>
    /// Fetches the branch (its last commit only) into a new working directory. A branch that does not exist yet gives an
    /// empty directory whose <see cref="GitWorkspace.Head"/> is null; a push creates it.
    /// </summary>
    /// <exception cref="GitOperationException">The repository cannot be reached or read.</exception>
    Task<GitWorkspace> CheckoutAsync(GitRemote remote, CancellationToken cancellationToken = default);

    /// <summary>
    /// Commits every change of the working directory and pushes it to the branch.
    /// </summary>
    /// <returns>The new commit; null when there was nothing to commit.</returns>
    /// <exception cref="GitOperationException">The commit or the push failed, for example because the branch moved.</exception>
    Task<string> CommitAndPushAsync(GitWorkspace workspace, GitRemote remote, string message, string authorName, string authorEmail, CancellationToken cancellationToken = default);
}
