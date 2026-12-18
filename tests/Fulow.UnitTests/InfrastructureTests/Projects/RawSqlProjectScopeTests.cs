using FluentAssertions;
using System.Text.RegularExpressions;

namespace Fulow.UnitTests.InfrastructureTests.Projects;

/// <summary>
/// Raw SQL is not covered by the EF project filter. Every file of the server that runs raw SQL is listed here with the
/// reason it is safe, so a new raw query cannot appear without someone deciding how it treats projects.
/// </summary>
[Trait("Category", "Unit")]
public partial class RawSqlProjectScopeTests
{
    /// <summary>
    /// Reviewed files, relative to the repository root, and why their SQL does not need a project condition.
    /// </summary>
    private static readonly Dictionary<string, string> _reviewed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["src/Fulow.Infrastructure/Services/Execution/DurableExecutionService.cs"] = "Row locks on DurableStates by occurrence id (ids of the batch or a due timer), and event delivery filtered by the ProjectId of the request.",
        ["src/Fulow.Infrastructure/HealthChecks/DbContextHealthCheck.cs"] = "SELECT 1 health probe, reads no data.",
        ["src/Fulow.Infrastructure/Services/Triggers/EventTriggerStore.cs"] = "Claims of event triggers and inserts of their events, by trigger id, across projects on purpose: the trigger service works for every project, and runs are started in the trigger's own project.",
        ["src/Fulow.Infrastructure/BackgroundServices/WorkflowEngineService.StepRuns.cs"] = "Reads the stamps of step runs by the run ids the engine holds, across projects on purpose: the engine works for every project.",
        ["src/Fulow.Infrastructure/BackgroundServices/WorkflowEngineService.Claims.cs"] = "Claims, releases and sweeps of workflow runs by id, across projects on purpose: the engine works for every project.",
        ["src/Fulow.Infrastructure/Services/Workflows/WorkflowPayloadStore.cs"] = "Inserts a payload with the project of the run it belongs to, given by the engine; reads go through the model and its project filter.",
        ["src/Fulow.Infrastructure/BackgroundServices/BackgroundAgentService.cs"] = "Claims due investigations by id, across projects on purpose; each task carries its project and the investigation runs inside that project's scope.",
        ["src/Fulow.Infrastructure/BackgroundServices/WorkflowAgentService.cs"] = "Claims the step runs of Agent nodes by id, across projects on purpose like the engine; the agent's run gives the project of everything it does.",
        ["src/Fulow.Infrastructure/BackgroundServices/KnowledgeIngestionService.cs"] = "Claims knowledge documents to embed by id, across projects on purpose; each document is then processed in its own project.",
        ["src/Fulow.Infrastructure/BackgroundServices/WorkflowKnowledgeService.cs"] = "Claims the step runs of Knowledge nodes by id, across projects on purpose like the agent service; the run gives the project of everything the node does.",
        ["src/Fulow.Infrastructure/Services/Workflows/WorkflowEngineSignal.cs"] = "Marks workflow runs by id for the engine, which works for every project; the callers are background services and commands that read the runs through the model.",
        ["src/Fulow.Infrastructure/Services/Workflows/WorkflowApprovalStore.cs"] = "Inserts the token of an answer, by id; the approval itself is read and changed through the model.",
        ["src/Fulow.Infrastructure/Persistence/DatabaseMigrator.cs"] = "Schema setup and seeding, runs outside any request.",
        ["src/Fulow.Infrastructure/Persistence/JobOccurrenceConcurrencyExtensions.cs"] = "Locks occurrence rows by id for background services, which work across projects.",
        ["src/Fulow.Infrastructure/Services/AdminService.cs"] = "Instance-level database statistics behind SystemAdministration permissions.",
        ["src/Fulow.Infrastructure/Services/Coordination/StatsDatabaseSnapshot.cs"] = "Corrects the instance-wide counters from table estimates, runs as an internal job.",
        ["src/Fulow.Infrastructure/Services/Setup/SetupService.cs"] = "Setup token of the instance, belongs to no project.",
    };

    [GeneratedRegex(@"SqlQueryRaw|ExecuteSqlRaw|FromSqlRaw|FromSql\(|FromSqlInterpolated|SqlQuery<|SqlQuery\(|ExecuteSql\(|ExecuteSqlInterpolated")]
    private static partial Regex RawSqlCall();

    [Fact]
    public void EveryRawSqlCallSite_HasBeenReviewedForProjects()
    {
        var root = FindRepositoryRoot();

        var found = new[] { "src/Fulow.Api", "src/Fulow.Application", "src/Fulow.Infrastructure" }
                    .SelectMany(dir => Directory.EnumerateFiles(Path.Combine(root, dir), "*.cs", SearchOption.AllDirectories))
                    .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}")
                                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                    .Where(file => RawSqlCall().IsMatch(File.ReadAllText(file)))
                    .Select(file => Path.GetRelativePath(root, file).Replace('\\', '/'))
                    .ToList();

        found.Except(_reviewed.Keys, StringComparer.OrdinalIgnoreCase)
             .Should()
             .BeEmpty("raw SQL bypasses the project filter: add a project condition, then list the file in _reviewed with the reason it is safe");
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Fulow.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Repository root (Fulow.slnx) not found.");
    }
}
