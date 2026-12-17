using FluentAssertions;
using Fulow.Application.Utils;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Fulow.UnitTests.UtilsTests;

/// <summary>
/// The image tags come from the VERSION files; the assemblies, the configuration page and the MCP server info must say the same.
/// </summary>
[Trait("Utils Unit Tests", "Assembly versions come from the VERSION files.")]
public class VersionFileTests
{
    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Fulow.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Fulow.slnx) not found.");
    }

    private static string ApiVersionFile() => File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "Fulow.Api", "VERSION")).Trim();

    // AssemblyVersion always has four parts: 1.6.6 in the file is 1.6.6.0 in the assembly.
    private static Version Numeric(string version)
    {
        var parts = Regex.Match(version, @"^\d+(\.\d+){0,3}").Value.Split('.').Select(int.Parse).Concat([0, 0, 0]).Take(4).ToArray();

        return new Version(parts[0], parts[1], parts[2], parts[3]);
    }

    [Fact]
    public void FulowVersion_ShouldBeTheApiVersionFile()
    {
        FulowVersion.Current.Should().Be(ApiVersionFile());
    }

    [Theory]
    [InlineData(typeof(Fulow.Api.AppStartup.McpExtensions))]
    [InlineData(typeof(FulowVersion))]
    [InlineData(typeof(Fulow.Domain.ActivityLog))]
    [InlineData(typeof(Fulow.Infrastructure.Persistence.Context.FulowDbContext))]
    public void ApiAssemblies_ShouldCarryTheApiVersionFile(Type typeInAssembly)
    {
        var version = ApiVersionFile();
        var assembly = typeInAssembly.Assembly;

        FulowVersion.Read(assembly).Should().Be(version);
        assembly.GetName().Version.Should().Be(Numeric(version));
        Numeric(assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()!.Version).Should().Be(Numeric(version));
    }

    [Fact]
    public void EveryProjectWithAVersionFile_ShouldImportTheVersionProps()
    {
        var src = Path.Combine(RepositoryRoot(), "src");

        var projectsWithVersion = Directory.GetFiles(src, "VERSION", SearchOption.AllDirectories)
                                           .Select(Path.GetDirectoryName)
                                           .Where(d => !d!.Contains($"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}"))
                                           .ToList();

        projectsWithVersion.Should().NotBeEmpty();

        foreach (var directory in projectsWithVersion)
        {
            var project = Directory.GetFiles(directory!, "*.csproj").Should().ContainSingle().Subject;

            File.ReadAllText(project).Should().Contain("Fulow.Version.props", because: $"{Path.GetFileName(project)} has a VERSION file");
            File.ReadAllText(project).Should().NotMatchRegex(@"<(Assembly|File|Informational)?Version>", because: $"{Path.GetFileName(project)} takes its version from the VERSION file");
        }
    }

    [Fact]
    public void Dockerfiles_ShouldCopyTheVersionPropsBeforeRestore()
    {
        var src = Path.Combine(RepositoryRoot(), "src");

        var dockerfiles = Directory.GetFiles(src, "VERSION", SearchOption.AllDirectories)
                                   .Select(f => Path.Combine(Path.GetDirectoryName(f)!, "Dockerfile"))
                                   .Where(File.Exists)
                                   .ToList();

        dockerfiles.Should().NotBeEmpty();

        foreach (var dockerfile in dockerfiles)
        {
            var text = File.ReadAllText(dockerfile);
            var copy = text.IndexOf("src/Fulow.Version.props", StringComparison.Ordinal);

            copy.Should().BeGreaterThan(-1, because: $"{dockerfile} builds a project that imports it");
            copy.Should().BeLessThan(text.IndexOf("dotnet restore", StringComparison.Ordinal), because: $"{dockerfile} restores the project, which imports it");
        }
    }
}
