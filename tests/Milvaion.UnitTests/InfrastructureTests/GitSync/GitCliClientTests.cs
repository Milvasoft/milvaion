using FluentAssertions;
using Milvaion.Application.GitSync;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.GitSync;
using Milvaion.UnitTests.ApplicationTests.GitSync;
using System.Diagnostics;

namespace Milvaion.UnitTests.InfrastructureTests.GitSync;

/// <summary>
/// Round trips through a real git against a bare repository in a temp folder. Skipped when git is not installed.
/// </summary>
public sealed class GitCliClientTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "milvaion-git-tests", Guid.NewGuid().ToString("N"));
    private readonly string _bare;
    private readonly GitCliClient _client = new(allowFileRemotes: true);

    public GitCliClientTests()
    {
        _bare = Path.Combine(_root, "remote.git");
        Directory.CreateDirectory(_bare);

        if (GitInstalled)
            Run(_bare, "init", "--bare", "--quiet");
    }

    private static bool GitInstalled { get; } = Probe();

    private GitRemote Remote(string branch = "main") => new(_bare, branch, GitAuthKind.None, null, null);

    [Fact]
    public async Task Push_ThenCheckout_ShouldRoundTripTheProject()
    {
        if (!GitInstalled)
            return;

        var job = GitOpsFormatTests.Job("Nightly report");
        var project = GitOpsFormat.FromProject([job], [GitOpsFormatTests.Flow("Daily ETL", job.Id)], [GitOpsFormatTests.Calendar("Holidays")]);

        string commit;

        using (var empty = await _client.CheckoutAsync(Remote("milvaion/prod")))
        {
            empty.Head.Should().BeNull("the branch does not exist yet");

            GitOpsWorkspace.WriteFiles(empty.Directory, "ops/milvaion", GitOpsFormat.ToFiles(project));

            commit = await _client.CommitAndPushAsync(empty, Remote("milvaion/prod"), "First export", "Ada", "ada@example.com");
        }

        commit.Should().MatchRegex("^[0-9a-f]{40}$");

        using var again = await _client.CheckoutAsync(Remote("milvaion/prod"));

        again.Head.Should().Be(commit);

        var read = GitOpsFormat.Read(GitOpsWorkspace.ReadFiles(again.Directory, "ops/milvaion"));

        read.Errors.Should().BeEmpty();
        read.Items.Keys.Should().BeEquivalentTo(project.Items.Keys);

        var plan = GitOpsPlanner.Plan(read, project, GitOpsPlanner.StateAfterPush(project), GitConflictPolicy.Manual, false);

        plan.Items.Should().OnlyContain(i => i.Change == GitSyncChange.Unchanged);

        // Writing the same state again commits nothing.
        GitOpsWorkspace.WriteFiles(again.Directory, "ops/milvaion", GitOpsFormat.ToFiles(project));
        (await _client.CommitAndPushAsync(again, Remote("milvaion/prod"), "Again", "Ada", "ada@example.com")).Should().BeNull();

        Run(_bare, "log", "-1", "--format=%an <%ae> %s", "milvaion/prod").Trim().Should().Be("Ada <ada@example.com> First export");
    }

    [Fact]
    public async Task Push_ShouldNotOverwriteABranchThatMoved()
    {
        if (!GitInstalled)
            return;

        var first = GitOpsFormat.FromProject([GitOpsFormatTests.Job("A")], [], []);
        var second = GitOpsFormat.FromProject([GitOpsFormatTests.Job("B")], [], []);

        using (var seed = await _client.CheckoutAsync(Remote()))
        {
            GitOpsWorkspace.WriteFiles(seed.Directory, "", GitOpsFormat.ToFiles(first));
            await _client.CommitAndPushAsync(seed, Remote(), "Seed", "Ada", null);
        }

        using var left = await _client.CheckoutAsync(Remote());
        using var right = await _client.CheckoutAsync(Remote());

        GitOpsWorkspace.WriteFiles(left.Directory, "", GitOpsFormat.ToFiles(second));
        await _client.CommitAndPushAsync(left, Remote(), "Left", "Ada", null);

        GitOpsWorkspace.WriteFiles(right.Directory, "", GitOpsFormat.ToFiles(GitOpsFormat.FromProject([GitOpsFormatTests.Job("C")], [], [])));

        await FluentActions.Awaiting(() => _client.CommitAndPushAsync(right, Remote(), "Right", "Bob", null)).Should().ThrowAsync<GitOperationException>();
    }

    [Fact]
    public async Task WriteFiles_ShouldLeaveOtherFilesOfTheRepository()
    {
        if (!GitInstalled)
            return;

        using var workspace = await _client.CheckoutAsync(Remote());

        File.WriteAllText(Path.Combine(workspace.Directory, "README.md"), "hello");
        Directory.CreateDirectory(Path.Combine(workspace.Directory, "jobs"));
        File.WriteAllText(Path.Combine(workspace.Directory, "jobs", "stale.json"), "{}");

        GitOpsWorkspace.WriteFiles(workspace.Directory, "", GitOpsFormat.ToFiles(GitOpsFormat.FromProject([GitOpsFormatTests.Job("A")], [], [])));

        File.Exists(Path.Combine(workspace.Directory, "README.md")).Should().BeTrue();
        File.Exists(Path.Combine(workspace.Directory, "jobs", "stale.json")).Should().BeFalse("files of removed items go");
        File.Exists(Path.Combine(workspace.Directory, "jobs", "a.json")).Should().BeTrue();
    }

    [Fact]
    public async Task UnreachableRemote_ShouldFailWithoutTheCredential()
    {
        if (!GitInstalled)
            return;

        var client = new GitCliClient();
        var remote = new GitRemote("https://127.0.0.1:9/none.git", "main", GitAuthKind.Token, "super-secret-token", null);

        var error = await FluentActions.Awaiting(() => client.CheckoutAsync(remote)).Should().ThrowAsync<GitOperationException>();

        error.Which.Message.Should().NotContain("super-secret-token");
    }

    [Theory]
    [InlineData("https://github.com/acme/ops.git")]
    [InlineData("git@github.com:acme/ops.git")]
    [InlineData("ssh://git@gitlab.example.com:2222/acme/ops.git")]
    public void NormalizeUrl_ShouldAcceptHttpsAndSsh(string url) => GitSyncService.NormalizeUrl(url).Should().Be(url);

    [Theory]
    [InlineData("file:///etc")]
    [InlineData("/var/repos/ops")]
    [InlineData("https://user:token@github.com/acme/ops.git")]
    [InlineData("ext::sh -c touch% /tmp/pwned")]
    public void NormalizeUrl_ShouldRefuseOtherTransportsAndEmbeddedCredentials(string url)
        => FluentActions.Invoking(() => GitSyncService.NormalizeUrl(url)).Should().Throw<ArgumentException>();

    [Theory]
    [InlineData("--upload-pack=evil")]
    [InlineData("a..b")]
    [InlineData("main.lock")]
    public void NormalizeBranch_ShouldRefuseUnsafeNames(string branch)
        => FluentActions.Invoking(() => GitSyncService.NormalizeBranch(branch)).Should().Throw<ArgumentException>();

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(_root))
                return;

            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);

            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool Probe()
    {
        try
        {
            Run(Path.GetTempPath(), "--version");

            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string Run(string directory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };

        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();

        process.WaitForExit();

        return process.ExitCode == 0 ? output : throw new InvalidOperationException(process.StandardError.ReadToEnd());
    }
}
