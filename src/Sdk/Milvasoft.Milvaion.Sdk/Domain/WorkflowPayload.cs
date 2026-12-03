using Milvasoft.Attributes.Annotations;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvasoft.Milvaion.Sdk.Domain;

/// <summary>
/// An output too large to keep in its step run, in the database payload store. It is deleted with its run.
/// </summary>
[Table(SchedulerTableNames.WorkflowPayloads)]
[DontIndexCreationDate]
public class WorkflowPayload : IProjectScoped
{
    /// <summary>
    /// Id; the reference is <c>db:</c> followed by it.
    /// </summary>
    [Key]
    public Guid Id { get; set; }

    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The run it belongs to.
    /// </summary>
    public Guid RunId { get; set; }

    /// <summary>
    /// The content.
    /// </summary>
    public string Content { get; set; }

    /// <summary>
    /// Size of the content in UTF-8 bytes.
    /// </summary>
    public int SizeBytes { get; set; }

    /// <summary>
    /// When it was stored.
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// The run.
    /// </summary>
    public virtual WorkflowRun Run { get; set; }
}
