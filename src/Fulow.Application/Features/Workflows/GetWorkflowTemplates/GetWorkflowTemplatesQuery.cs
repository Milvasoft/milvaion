using Fulow.Application.Workflows;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.Workflows.GetWorkflowTemplates;

/// <summary>
/// The template gallery: workflows to start from.
/// </summary>
public record GetWorkflowTemplatesQuery : IQuery<List<WorkflowGalleryTemplate>>;

/// <summary>
/// Handles the gallery.
/// </summary>
public class GetWorkflowTemplatesQueryHandler : IInterceptable, IQueryHandler<GetWorkflowTemplatesQuery, List<WorkflowGalleryTemplate>>
{
    /// <inheritdoc/>
    public Task<Response<List<WorkflowGalleryTemplate>>> Handle(GetWorkflowTemplatesQuery request, CancellationToken cancellationToken)
        => Task.FromResult(Response<List<WorkflowGalleryTemplate>>.Success([.. WorkflowTemplateGallery.All]));
}
