using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Workflows.Expressions;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json;

namespace Milvaion.Application.Features.Workflows.PreviewExpression;

/// <summary>
/// Handles the expression preview. A template that fails is a normal answer with an error, not a failed request.
/// </summary>
public class PreviewExpressionQueryHandler : IInterceptable, IQueryHandler<PreviewExpressionQuery, ExpressionPreviewDto>
{
    /// <inheritdoc/>
    public Task<Response<ExpressionPreviewDto>> Handle(PreviewExpressionQuery request, CancellationToken cancellationToken)
    {
        ExpressionPreviewDto preview;

        try
        {
            var value = ExpressionTemplate.Parse(request.Template).Evaluate(request.Context);

            preview = new ExpressionPreviewDto
            {
                Value = value,
                Type = value?.GetValueKind() switch
                {
                    null => "null",
                    JsonValueKind.String => "string",
                    JsonValueKind.Number => "number",
                    JsonValueKind.Object => "object",
                    JsonValueKind.Array => "array",
                    _ => "boolean",
                },
            };
        }
        catch (ExpressionException ex)
        {
            preview = new ExpressionPreviewDto { Error = ex.Message };
        }

        return Task.FromResult(Response<ExpressionPreviewDto>.Success(preview));
    }
}
