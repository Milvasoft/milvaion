using Milvasoft.Attributes.Annotations;
using Milvasoft.Milvaion.Sdk.Models;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.WorkerDtos;

/// <summary>
/// Worker list DTO for UI.
/// Maps from CachedWorker (Redis model), not MilvaionWorker (DB entity).
/// </summary>
public class WorkerDto
{
    /// <summary>
    /// Worker unique identifier.
    /// </summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// Display name of the worker.
    /// </summary>
    public string DisplayName { get; set; }

    /// <summary>
    /// Routing patterns supported by the worker.
    /// </summary>
    public Dictionary<string, string> RoutingPatterns { get; set; }

    /// <summary>
    /// Job name and jobdata definition pair this worker handles.
    /// </summary>
    public Dictionary<string, string> JobDataDefinitions { get; set; } = [];

    /// <summary>
    /// Job name and result schema definition pair this worker handles.
    /// </summary>
    public Dictionary<string, string> JobResultDefinitions { get; set; } = [];

    /// <summary>
    /// Job names that the worker can execute.
    /// </summary>
    public List<string> JobNames { get; set; }

    /// <summary>
    /// Current number of jobs being processed by the worker.
    /// </summary>
    public int CurrentJobs { get; set; }

    /// <summary>
    /// Maximum number of jobs the worker runs at once, as the worker reports it (0 when it does not).
    /// </summary>
    public int MaxParallelJobs { get; set; }

    /// <summary>
    /// Total physical memory usage (working set) across all instances, in bytes.
    /// </summary>
    public long MemoryBytes { get; set; }

    /// <summary>
    /// Average CPU usage percentage across all instances (0-100).
    /// </summary>
    public double CpuUsagePercent { get; set; }

    /// <summary>
    /// Status of the worker (e.g., Online, Offline).
    /// </summary>
    public string Status { get; set; }

    /// <summary>
    /// Gets or sets the timestamp of the most recent successful heartbeat received from the monitored source.
    /// </summary>
    public DateTime? LastHeartbeat { get; set; }

    /// <summary>
    /// Registration timestamp of the worker.
    /// </summary>
    public DateTime RegisteredAt { get; set; }

    /// <summary>
    /// Version of the worker software.
    /// </summary>
    public string Version { get; set; }

    /// <summary>
    /// Metadata associated with the worker in JSON format.
    /// </summary>
    public WorkerMetadata Metadata { get; set; }

    /// <summary>
    /// Active worker instances (replicas).
    /// </summary>
    public List<WorkerInstance> Instances { get; set; } = [];

    /// <summary>
    /// How the worker gets its jobs: <c>Gateway</c> (over HTTP with an API key, for that key's project only) or
    /// <c>Broker</c> (RabbitMQ or Kafka, for every project).
    /// </summary>
    public string ConnectsThrough { get; set; }

    /// <summary>
    /// The project a gateway worker serves. Null for a broker worker, which serves every project.
    /// </summary>
    public int? ProjectId { get; set; }

    /// <summary>
    /// Slug of <see cref="ProjectId"/>.
    /// </summary>
    public string ProjectSlug { get; set; }

    /// <summary>
    /// Name of <see cref="ProjectId"/>.
    /// </summary>
    public string ProjectName { get; set; }

    /// <summary>
    /// Projection expression for mapping CachedWorker to WorkerDto.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<CachedWorker, WorkerDto>> Projection { get; } = r => new WorkerDto
    {
        WorkerId = r.WorkerId,
        DisplayName = r.DisplayName,
        RoutingPatterns = r.RoutingPatterns,
        JobDataDefinitions = r.JobDataDefinitions,
        JobResultDefinitions = r.JobResultDefinitions,
        JobNames = r.JobNames,
        CurrentJobs = r.CurrentJobs,
        MaxParallelJobs = r.MaxParallelJobs,
        MemoryBytes = r.MemoryBytes,
        CpuUsagePercent = r.CpuUsagePercent,
        Status = r.Status.ToString(),
        LastHeartbeat = r.LastHeartbeat,
        RegisteredAt = r.RegisteredAt,
        Version = r.Version,
        Metadata = r.Metadata,
        Instances = r.Instances
    };
}
