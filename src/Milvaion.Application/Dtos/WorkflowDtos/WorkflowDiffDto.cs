using Milvasoft.Attributes.Annotations;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// What changed between two versions of a workflow.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowDiffDto
{
    /// <summary>
    /// Settings that changed. A draft has none of its own.
    /// </summary>
    public List<WorkflowFieldDiffDto> Settings { get; set; } = [];

    /// <summary>
    /// Steps that were added, removed or changed.
    /// </summary>
    public List<WorkflowStepDiffDto> Steps { get; set; } = [];

    /// <summary>
    /// Edges that were added or removed.
    /// </summary>
    public List<WorkflowEdgeDiffDto> Edges { get; set; } = [];
}

/// <summary>
/// A field that changed.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowFieldDiffDto
{
    /// <summary>
    /// Name of the field.
    /// </summary>
    public string Field { get; set; }

    /// <summary>
    /// Value before.
    /// </summary>
    public JsonNode From { get; set; }

    /// <summary>
    /// Value after.
    /// </summary>
    public JsonNode To { get; set; }
}

/// <summary>
/// A step that changed.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowStepDiffDto
{
    /// <summary>
    /// Step id.
    /// </summary>
    public Guid StepId { get; set; }

    /// <summary>
    /// Step key.
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// Step name.
    /// </summary>
    public string StepName { get; set; }

    /// <summary>
    /// added, removed or changed.
    /// </summary>
    public string Change { get; set; }

    /// <summary>
    /// Fields that changed, of a changed step.
    /// </summary>
    public List<WorkflowFieldDiffDto> Fields { get; set; } = [];
}

/// <summary>
/// An edge that was added or removed.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowEdgeDiffDto
{
    /// <summary>
    /// added or removed.
    /// </summary>
    public string Change { get; set; }

    /// <summary>
    /// Key of the source step.
    /// </summary>
    public string SourceKey { get; set; }

    /// <summary>
    /// Output port of the source step.
    /// </summary>
    public string SourcePort { get; set; }

    /// <summary>
    /// Key of the target step.
    /// </summary>
    public string TargetKey { get; set; }
}
