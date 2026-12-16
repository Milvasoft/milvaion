using Microsoft.EntityFrameworkCore;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// What the durable code of an occurrence recorded (<c>StepAsync</c>, <c>SleepAsync</c>, <c>WaitForEventAsync</c>), and
/// while it is suspended, what it waits for. Created with the first checkpoint a worker reports.
/// </summary>
[Table("DurableStates")]
[Index(nameof(SuspendedUntil))]
[Index(nameof(ProjectId), nameof(WaitEvent))]
public class DurableState : IProjectScoped
{
    /// <summary>
    /// The occurrence.
    /// </summary>
    [Key]
    public Guid OccurrenceId { get; set; }

    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The attempt of a workflow step the state belongs to. A new attempt starts from scratch.
    /// </summary>
    public int Attempt { get; set; }

    /// <summary>
    /// How often the occurrence was resumed. Updates of an earlier run are ignored.
    /// </summary>
    public int Resume { get; set; }

    /// <summary>
    /// The run (<see cref="Resume"/>) that suspended, while the occurrence is suspended; null while it runs.
    /// </summary>
    public int? SuspendedRun { get; set; }

    /// <summary>
    /// When to resume the occurrence: its timer, or the deadline of its wait. Set to now when the event arrives.
    /// </summary>
    public DateTime? SuspendedUntil { get; set; }

    /// <summary>
    /// The event the suspended occurrence waits for.
    /// </summary>
    [MaxLength(100)]
    public string WaitEvent { get; set; }

    /// <summary>
    /// Only an event with this correlation counts; null takes any.
    /// </summary>
    [MaxLength(200)]
    public string WaitCorrelation { get; set; }

    /// <summary>
    /// The position of the wait among the checkpoints.
    /// </summary>
    public int? WaitSeq { get; set; }

    /// <summary>
    /// The job message the worker received, sent again on resume with the checkpoints.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Job { get; set; }

    /// <summary>
    /// The checkpoints, a JSON array of <c>DurableCheckpoint</c> ordered by position.
    /// </summary>
    [Required]
    [Column(TypeName = "jsonb")]
    public string Checkpoints { get; set; } = "[]";

    /// <summary>
    /// When the first checkpoint arrived.
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When the state last changed.
    /// </summary>
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// An event sent to the project (POST workflows/events), kept a short while: a durable wait that starts just before it
/// arrives, while its worker is still reporting the suspension, still gets it.
/// </summary>
[Table("DurableEvents")]
[Index(nameof(ProjectId), nameof(Name), nameof(ReceivedAt))]
[Index(nameof(ReceivedAt))]
public class DurableEventRecord : IProjectScoped
{
    /// <summary>
    /// Id.
    /// </summary>
    [Key]
    public Guid Id { get; set; }

    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The event name.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// The event's correlation, if it has one.
    /// </summary>
    [MaxLength(200)]
    public string Correlation { get; set; }

    /// <summary>
    /// The payload as JSON.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Payload { get; set; }

    /// <summary>
    /// When the API received it.
    /// </summary>
    public DateTime ReceivedAt { get; set; }
}
