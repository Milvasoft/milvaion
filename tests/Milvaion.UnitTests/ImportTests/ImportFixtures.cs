using Milvaion.Application.Importing;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// The fixture exports under ImportTests/Fixtures and the environment their golden plans are made with.
/// </summary>
public static class ImportFixtures
{
    /// <summary>
    /// The folder of a source's fixtures in the test output.
    /// </summary>
    public static string Folder(string source) => Path.Combine(AppContext.BaseDirectory, "ImportTests", "Fixtures", source);

    /// <summary>
    /// Every file of a source's fixture folder, sorted by name.
    /// </summary>
    public static List<ImportFile> Files(string source) => [.. Directory.GetFiles(Folder(source)).OrderBy(f => f, StringComparer.Ordinal).Select(f => new ImportFile { Name = Path.GetFileName(f), Content = File.ReadAllText(f) })];

    /// <summary>
    /// A project with an HTTP, a Command and a SQL worker, an OpenAI connection and one existing secret.
    /// </summary>
    public static ImportEnvironment Environment() => new()
    {
        Workers =
        [
            new ImportWorkerInfo("http-worker-01", true, ["HttpRequestSenderJob"]),
            new ImportWorkerInfo("command-worker-01", true, ["CommandExecutionJob"]),
            new ImportWorkerInfo("sql-worker-01", true, ["SqlExecutionJob"]),
        ],
        AiConnections = [("main-openai", "OpenAI")],
        ConnectorConnections = [("slack", "team-slack")],
        SecretNames = new HashSet<string>(["n8n-slack-bot"], StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>
    /// The plan of a source's fixture.
    /// </summary>
    public static ImportPlan Plan(ImportSource source, string folder, ImportOptions options = null, ImportEnvironment environment = null)
        => ImportPlanner.Plan(source, Files(folder), options ?? new ImportOptions(), environment ?? Environment());

    /// <summary>
    /// The golden file of a source in the source tree, so UPDATE_GOLDEN=1 can rewrite it.
    /// </summary>
    public static string GoldenSourcePath(string source)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "Milvaion.UnitTests.csproj")))
            directory = directory.Parent;

        return directory == null ? null : Path.Combine(directory.FullName, "ImportTests", "Golden", $"{source}.plan.json");
    }

    /// <summary>
    /// The golden file of a source in the test output.
    /// </summary>
    public static string GoldenOutputPath(string source) => Path.Combine(AppContext.BaseDirectory, "ImportTests", "Golden", $"{source}.plan.json");
}
