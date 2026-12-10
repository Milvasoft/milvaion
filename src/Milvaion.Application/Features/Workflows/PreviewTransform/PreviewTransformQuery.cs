using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.PreviewTransform;

/// <summary>
/// Runs the configuration of a Transform node against sample data, with the limits the engine uses.
/// </summary>
public record PreviewTransformQuery : IQuery<TransformPreviewDto>
{
    /// <summary>
    /// Configuration of the node: <c>{ mode, expression }</c>, or a Filter, Map or Aggregate.
    /// </summary>
    public JsonObject Config { get; set; }

    /// <summary>
    /// The document it reads: <c>input</c>, <c>run</c> and <c>steps.&lt;key&gt;.result</c>, as a run would give it.
    /// </summary>
    public JsonElement Sample { get; set; }
}

/// <summary>
/// What a Transform gave for sample data.
/// </summary>
public class TransformPreviewDto
{
    /// <summary>
    /// The JSONata expression that ran; for Filter, Map and Aggregate the one they are made into.
    /// </summary>
    public string Expression { get; set; }

    /// <summary>
    /// The result; null when there is none or it failed.
    /// </summary>
    public JsonNode Result { get; set; }

    /// <summary>
    /// Why it failed; null when it did not.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// How long it took, in milliseconds.
    /// </summary>
    public double DurationMs { get; set; }
}

/// <summary>
/// Handles the preview. A configuration that fails is a normal answer with an error, not a failed request.
/// </summary>
public class PreviewTransformQueryHandler : IInterceptable, IQueryHandler<PreviewTransformQuery, TransformPreviewDto>
{
    /// <inheritdoc/>
    public Task<Response<TransformPreviewDto>> Handle(PreviewTransformQuery request, CancellationToken cancellationToken)
    {
        var preview = new TransformPreviewDto();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();

        try
        {
            preview.Expression = WorkflowTransform.BuildExpression(request.Config);

            var document = request.Sample.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : request.Sample.GetRawText();
            var result = WorkflowTransform.Evaluate(preview.Expression, document);

            preview.Result = result == null ? null : JsonNode.Parse(result);
        }
        catch (FormatException ex)
        {
            preview.Error = ex.Message;
        }

        preview.DurationMs = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;

        return Task.FromResult(Response<TransformPreviewDto>.Success(preview));
    }
}
