using Milvaion.Application.GitSync;
using System.Diagnostics;
using System.Text;

namespace Milvaion.Infrastructure.Services.GitSync;

/// <summary>
/// <see cref="IGitClient"/> over the <c>git</c> command line.
/// </summary>
/// <remarks>
/// <para>The git CLI rather than LibGit2Sharp: the libgit2 bundled with LibGit2Sharp has no SSH support, and its native
/// binaries have to match the platform (musl, arm64) of every image. git and OpenSSH come from the operating system and
/// support every remote and sign-in the providers offer.</para>
/// <para>Credentials never appear on the command line, where other processes could read them: a token goes in an
/// <c>http.extraHeader</c> set through <c>GIT_CONFIG_*</c> environment variables, and an SSH key in a file only the
/// process can read, deleted with the working directory. Hooks are switched off, prompts are refused, and only https
/// and ssh remotes are allowed.</para>
/// </remarks>
public sealed class GitCliClient(string gitPath = "git", bool allowFileRemotes = false) : IGitClient
{
    /// <summary>Longest a single git command may run.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromMinutes(3);

    private readonly string _gitPath = gitPath;
    private readonly bool _allowFileRemotes = allowFileRemotes;

    /// <inheritdoc/>
    public async Task<GitWorkspace> CheckoutAsync(GitRemote remote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(remote);

        var root = Path.Combine(Path.GetTempPath(), "milvaion-git", Guid.NewGuid().ToString("N"));
        var directory = Path.Combine(root, "repo");

        Directory.CreateDirectory(directory);

        var workspace = new GitWorkspace(directory, null, () => DeleteDirectory(root));

        try
        {
            var environment = await PrepareAuthAsync(remote, root, cancellationToken);

            await RunAsync(directory, environment, cancellationToken, "init", "--quiet");
            await RunAsync(directory, environment, cancellationToken, "remote", "add", "origin", remote.Url);

            var branchExists = await RunAsync(directory, environment, cancellationToken, "ls-remote", "--heads", "origin", $"refs/heads/{remote.Branch}");

            if (string.IsNullOrWhiteSpace(branchExists))
            {
                await RunAsync(directory, environment, cancellationToken, "checkout", "--quiet", "-b", remote.Branch);

                return workspace;
            }

            await RunAsync(directory, environment, cancellationToken, "fetch", "--quiet", "--depth", "1", "origin", $"refs/heads/{remote.Branch}:refs/remotes/origin/{remote.Branch}");
            await RunAsync(directory, environment, cancellationToken, "checkout", "--quiet", "-b", remote.Branch, $"origin/{remote.Branch}");

            workspace.Head = (await RunAsync(directory, environment, cancellationToken, "rev-parse", "HEAD")).Trim();

            return workspace;
        }
        catch
        {
            workspace.Dispose();
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<string> CommitAndPushAsync(GitWorkspace workspace, GitRemote remote, string message, string authorName, string authorEmail, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        var root = Path.GetDirectoryName(workspace.Directory)!;
        var environment = await PrepareAuthAsync(remote, root, cancellationToken);

        environment["GIT_AUTHOR_NAME"] = environment["GIT_COMMITTER_NAME"] = string.IsNullOrWhiteSpace(authorName) ? "Milvaion" : authorName;
        environment["GIT_AUTHOR_EMAIL"] = environment["GIT_COMMITTER_EMAIL"] = string.IsNullOrWhiteSpace(authorEmail) ? "milvaion@localhost" : authorEmail;

        await RunAsync(workspace.Directory, environment, cancellationToken, "add", "--all");

        var status = await RunAsync(workspace.Directory, environment, cancellationToken, "status", "--porcelain");

        if (string.IsNullOrWhiteSpace(status))
            return null;

        await RunAsync(workspace.Directory, environment, cancellationToken, "commit", "--quiet", "--no-verify", "-m", string.IsNullOrWhiteSpace(message) ? "Update from Milvaion" : message);

        // Without --force: a branch that moved since the checkout is refused, never overwritten.
        await RunAsync(workspace.Directory, environment, cancellationToken, "push", "--quiet", "--no-verify", "origin", $"HEAD:refs/heads/{remote.Branch}");

        workspace.Head = (await RunAsync(workspace.Directory, environment, cancellationToken, "rev-parse", "HEAD")).Trim();

        return workspace.Head;
    }

    private async Task<Dictionary<string, string>> PrepareAuthAsync(GitRemote remote, string root, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_ALLOW_PROTOCOL"] = _allowFileRemotes ? "https:ssh:file" : "https:ssh",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null",
        };

        var config = new List<(string Key, string Value)>
        {
            ("core.hooksPath", OperatingSystem.IsWindows() ? "NUL" : "/dev/null"),
            ("core.autocrlf", "false"),
            ("init.defaultBranch", remote.Branch),
            ("credential.helper", string.Empty),
            ("commit.gpgSign", "false"),
        };

        switch (remote.AuthKind)
        {
            case GitAuthKind.Token:
                var user = string.IsNullOrWhiteSpace(remote.TokenUserName) ? "x-access-token" : remote.TokenUserName.Trim();
                var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{remote.Credential}"));

                config.Add(("http.extraHeader", $"Authorization: Basic {basic}"));
                break;

            case GitAuthKind.SshKey:
                var keyFile = Path.Combine(root, "key");
                var knownHosts = Path.Combine(root, "known_hosts");
                var key = remote.Credential.Replace("\r\n", "\n").Trim() + "\n";

                await File.WriteAllTextAsync(keyFile, key, new UTF8Encoding(false), cancellationToken);
                await File.WriteAllTextAsync(knownHosts, string.Empty, cancellationToken);

                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(keyFile, UnixFileMode.UserRead | UnixFileMode.UserWrite);

                // The host key is accepted the first time and checked after that, within this operation.
                environment["GIT_SSH_COMMAND"] = $"ssh -i \"{keyFile}\" -o IdentitiesOnly=yes -o BatchMode=yes -o StrictHostKeyChecking=accept-new -o UserKnownHostsFile=\"{knownHosts}\"";
                break;
        }

        environment["GIT_CONFIG_COUNT"] = config.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

        for (var i = 0; i < config.Count; i++)
        {
            environment[$"GIT_CONFIG_KEY_{i}"] = config[i].Key;
            environment[$"GIT_CONFIG_VALUE_{i}"] = config[i].Value;
        }

        return environment;
    }

    private async Task<string> RunAsync(string directory, Dictionary<string, string> environment, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new ProcessStartInfo(_gitPath)
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        foreach (var (name, value) in environment)
            start.Environment[name] = value;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(CommandTimeout);

        Process process;

        try
        {
            process = Process.Start(start) ?? throw new GitOperationException("git could not be started.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new GitOperationException("git is not installed on the Milvaion server. Install git (and openssh-client for SSH remotes).", ex);
        }

        using (process)
        {
            process.StandardInput.Close();

            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);

            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (InvalidOperationException)
                {
                    // Already exited.
                }

                if (cancellationToken.IsCancellationRequested)
                    throw;

                throw new GitOperationException($"git {arguments[0]} did not finish within {CommandTimeout.TotalMinutes:0} minutes.");
            }

            var stdout = await output;
            var stderr = await error;

            if (process.ExitCode != 0)
                throw new GitOperationException($"git {arguments[0]} failed: {Clean(stderr, environment)}");

            return stdout;
        }
    }

    // git does not print the header, but a URL with an embedded password would be echoed back; neither leaves here.
    private static string Clean(string text, Dictionary<string, string> environment)
    {
        var cleaned = (text ?? string.Empty).Trim();

        foreach (var (name, value) in environment.Where(e => e.Key.StartsWith("GIT_CONFIG_VALUE_", StringComparison.Ordinal) && e.Value.StartsWith("Authorization:", StringComparison.Ordinal)))
            cleaned = cleaned.Replace(value, "***", StringComparison.Ordinal);

        cleaned = System.Text.RegularExpressions.Regex.Replace(cleaned, @"(https?://)[^/@\s]+@", "$1***@");

        return cleaned.Length > 1000 ? cleaned[..1000] : cleaned;
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;

            // git makes its object files read-only.
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
            // Left for the temp cleanup of the host.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
