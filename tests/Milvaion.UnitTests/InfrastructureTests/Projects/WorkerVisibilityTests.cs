using FluentAssertions;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Services.Projects;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using Moq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Milvaion.UnitTests.InfrastructureTests.Projects;

/// <summary>
/// Which workers a project sees: broker workers serve every project, gateway workers the project of their key.
/// </summary>
[Trait("Category", "Unit")]
public class WorkerVisibilityTests
{
    private const int _default = 1;
    private const int _retail = 2;

    private static readonly List<CachedWorker> _workers =
    [
        new() { WorkerId = "rabbit-worker" },
        new() { WorkerId = "HTTP-Worker-01" },
        new() { WorkerId = "retail-worker" },
    ];

    private static IWorkerProjectDirectory Directory()
    {
        IReadOnlyDictionary<string, int> projects = new Dictionary<string, int> { ["http-worker-01"] = _default, ["retail-worker"] = _retail };
        var directory = new Mock<IWorkerProjectDirectory>();

        directory.Setup(d => d.GetGatewayProjectsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(projects);

        return directory.Object;
    }

    [Fact]
    public async Task Default_SeesBrokerWorkersAndItsOwnGatewayWorkers()
    {
        var visible = await WorkerVisibility.FilterAsync(_workers, FakeProjectContext.Resolved(_default), Directory(), default);

        visible.Select(w => w.WorkerId).Should().BeEquivalentTo(["rabbit-worker", "HTTP-Worker-01"]);
    }

    [Fact]
    public async Task Retail_SeesBrokerWorkersAndItsOwnGatewayWorkers_NotDefaults()
    {
        var visible = await WorkerVisibility.FilterAsync(_workers, FakeProjectContext.Resolved(_retail), Directory(), default);

        visible.Select(w => w.WorkerId).Should().BeEquivalentTo(["rabbit-worker", "retail-worker"]);
    }

    [Fact]
    public async Task SystemScope_SeesEveryWorker_AndAnUnresolvedRequestNone()
    {
        (await WorkerVisibility.FilterAsync(_workers, FakeProjectContext.System(), Directory(), default)).Should().HaveCount(3);
        (await WorkerVisibility.FilterAsync(_workers, FakeProjectContext.Unresolved(), Directory(), default)).Should().BeEmpty();
        (await WorkerVisibility.CanSeeAsync("rabbit-worker", FakeProjectContext.Unresolved(), Directory(), default)).Should().BeFalse();
    }

    [Theory]
    [InlineData("retail-worker", _retail, true)]
    [InlineData("retail-worker", _default, false)]
    [InlineData("http-worker-01", _retail, false)]
    [InlineData("rabbit-worker", _default, true)]
    [InlineData("rabbit-worker", _retail, false)]
    public async Task Removing_IsForTheOwnProject_AndBrokerWorkersForDefaultOnly(string workerId, int projectId, bool allowed)
    {
        var context = new FakeProjectContextWithDefault(projectId);

        (await WorkerVisibility.CanRemoveAsync(workerId, context, Directory(), default)).Should().Be(allowed);
    }

    [Fact]
    public void ProjectOf_IsCaseInsensitive_AndNullForBrokerWorkers()
    {
        var projects = new Dictionary<string, int> { ["http-worker-01"] = _default };

        WorkerProjects.ProjectOf(projects, "HTTP-WORKER-01").Should().Be(_default);
        WorkerProjects.ProjectOf(projects, "rabbit").Should().BeNull();
        WorkerProjects.Serves(projects, "rabbit", _retail).Should().BeTrue();
        WorkerProjects.Serves(projects, "http-worker-01", _retail).Should().BeFalse();
    }

    [Fact]
    public void SdkAssembly_ReportsThePackageVersion()
    {
        // Workers report the informational version of the SDK assembly as their SDK version. It used to be 1.0.0,
        // because the projects set PackageVersion only.
        var csproj = FindRepositoryFile(Path.Combine("src", "Sdk", "Milvasoft.Milvaion.Sdk.Worker", "Milvasoft.Milvaion.Sdk.Worker.csproj"));
        var packageVersion = Regex.Match(File.ReadAllText(csproj), "<PackageVersion>(.*?)</PackageVersion>").Groups[1].Value;

        var reported = typeof(WorkerListenerPublisher).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

        packageVersion.Should().NotBeNullOrEmpty();
        reported.Should().Be(packageVersion);
    }

    private static string FindRepositoryFile(string relativePath)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, relativePath);

            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException(relativePath);
    }

    private sealed class FakeProjectContextWithDefault(int projectId) : IProjectContext
    {
        public ProjectScopeKind Kind => ProjectScopeKind.Resolved;

        public int ProjectId { get; } = projectId;

        public string ProjectSlug => null;

        public bool BypassFilter => false;

        public IDisposable EnterSystemScope() => throw new NotSupportedException();

        public IDisposable EnterProjectScope(int projectId) => throw new NotSupportedException();
    }
}
