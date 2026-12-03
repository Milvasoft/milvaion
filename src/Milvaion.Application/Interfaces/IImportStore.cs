using Milvaion.Application.Importing;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Reads what an import plan needs to know about the current project, and applies a plan to it.
/// </summary>
public interface IImportStore
{
    /// <summary>
    /// Workers, AI connections, connector connections, secret names and earlier imports of the current project.
    /// </summary>
    Task<ImportEnvironment> LoadEnvironmentAsync(ImportSource source, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates or updates the selected items of the plan in the current project, in one transaction, and records where
    /// each came from. Items an earlier import created are updated or left as they are, never created twice.
    /// </summary>
    /// <param name="plan">The plan, made just before with the current environment.</param>
    /// <param name="keys">Keys of the items to apply. The items they depend on are applied too.</param>
    /// <param name="cancellationToken"></param>
    Task<ImportReport> ApplyAsync(ImportPlan plan, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default);

    /// <summary>
    /// What earlier imports created in the current project, newest first.
    /// </summary>
    Task<List<ImportedItemDto>> ListAsync(string source, CancellationToken cancellationToken = default);
}

/// <summary>
/// A job or workflow an import created.
/// </summary>
public sealed class ImportedItemDto
{
    /// <summary>Source tool.</summary>
    public string Source { get; set; }

    /// <summary>Job or Workflow (StepJob for the jobs of workflow steps).</summary>
    public string Kind { get; set; }

    /// <summary>Id in the source tool.</summary>
    public string OriginalId { get; set; }

    /// <summary>Id of the job or workflow.</summary>
    public Guid EntityId { get; set; }

    /// <summary>Name when it was imported.</summary>
    public string Name { get; set; }

    /// <summary>Converted or NeedsAttention.</summary>
    public string Status { get; set; }

    /// <summary>When it was last imported.</summary>
    public DateTime ImportedAt { get; set; }

    /// <summary>Who imported it last.</summary>
    public string ImportedBy { get; set; }
}
