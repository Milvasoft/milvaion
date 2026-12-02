using Milvaion.Application.Dtos.WorkflowDtos;
using Milvasoft.Components.CQRS.Query;
using System.Text.Json;

namespace Milvaion.Application.Features.Workflows.PreviewExpression;

/// <summary>
/// Evaluates an expression template against sample data.
/// </summary>
public record PreviewExpressionQuery : IQuery<ExpressionPreviewDto>
{
    /// <summary>
    /// Text with <c>{{ … }}</c> expressions.
    /// </summary>
    public string Template { get; set; }

    /// <summary>
    /// Data to evaluate against: <c>input</c>, <c>steps</c>, <c>run</c>, <c>item</c> and <c>index</c>.
    /// </summary>
    public JsonElement Context { get; set; }
}
