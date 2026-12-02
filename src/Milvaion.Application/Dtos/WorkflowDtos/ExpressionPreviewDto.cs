using Milvasoft.Attributes.Annotations;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// Result of an expression preview.
/// </summary>
[ExcludeFromMetadata]
public class ExpressionPreviewDto
{
    /// <summary>
    /// The value the template evaluates to. Secret references stay as they are written.
    /// </summary>
    public JsonNode Value { get; set; }

    /// <summary>
    /// JSON type of the value: string, number, boolean, object, array or null. Null when there is an error.
    /// </summary>
    public string Type { get; set; }

    /// <summary>
    /// Why the template cannot be parsed or evaluated; null when it can.
    /// </summary>
    public string Error { get; set; }
}
