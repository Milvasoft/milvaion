using FluentValidation;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Knowledge;
using Milvaion.Application.Knowledge;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Knowledge;

/// <summary>
/// A knowledge base as listed.
/// </summary>
public class KnowledgeBaseDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What it holds.</summary>
    public string Description { get; set; }

    /// <summary>AI connection of the embedding model.</summary>
    public string ConnectionName { get; set; }

    /// <summary>The embedding model.</summary>
    public string EmbeddingModel { get; set; }

    /// <summary>Length the vectors are shortened to; null for the model's own.</summary>
    public int? Dimensions { get; set; }

    /// <summary>Most characters in a chunk.</summary>
    public int ChunkSize { get; set; }

    /// <summary>Characters a chunk repeats from the one before.</summary>
    public int ChunkOverlap { get; set; }

    /// <summary>Number of documents.</summary>
    public int DocumentCount { get; set; }

    /// <summary>Number of chunks of the documents.</summary>
    public int ChunkCount { get; set; }

    /// <summary>When it was created.</summary>
    public DateTime CreationDate { get; set; }
}

/// <summary>
/// A document of a knowledge base as listed.
/// </summary>
public class KnowledgeDocumentDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>text, file or workflow.</summary>
    public string Source { get; set; }

    /// <summary>The file it was read from.</summary>
    public string FileRef { get; set; }

    /// <summary>Where processing got to.</summary>
    public KnowledgeDocumentStatus Status { get; set; }

    /// <summary>Why processing failed, or why it is tried again.</summary>
    public string Error { get; set; }

    /// <summary>Number of chunks.</summary>
    public int ChunkCount { get; set; }

    /// <summary>Length of the text.</summary>
    public int CharacterCount { get; set; }

    /// <summary>When it was added.</summary>
    public DateTime CreationDate { get; set; }

    /// <summary>When it last changed.</summary>
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>
/// The fields of a knowledge base.
/// </summary>
public abstract record KnowledgeBaseFields
{
    /// <summary>Name, unique in the project.</summary>
    public string Name { get; set; }

    /// <summary>What it holds; agents are told it.</summary>
    public string Description { get; set; }

    /// <summary>AI connection of the embedding model.</summary>
    public string ConnectionName { get; set; }

    /// <summary>The embedding model.</summary>
    public string EmbeddingModel { get; set; }

    /// <summary>Length the vectors are shortened to; null for the model's own.</summary>
    public int? Dimensions { get; set; }

    /// <summary>Most characters in a chunk.</summary>
    public int ChunkSize { get; set; } = 1000;

    /// <summary>Characters a chunk repeats from the one before.</summary>
    public int ChunkOverlap { get; set; } = 150;

    /// <summary>Writes the fields to the base.</summary>
    public void ApplyTo(KnowledgeBase knowledgeBase)
    {
        knowledgeBase.Name = Name.Trim();
        knowledgeBase.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
        knowledgeBase.ConnectionName = ConnectionName.Trim();
        knowledgeBase.EmbeddingModel = EmbeddingModel.Trim();
        knowledgeBase.Dimensions = Dimensions;
        knowledgeBase.ChunkSize = ChunkSize;
        knowledgeBase.ChunkOverlap = ChunkOverlap;
    }
}

/// <summary>
/// Checks the fields of a knowledge base.
/// </summary>
public abstract class KnowledgeBaseFieldsValidator<T> : AbstractValidator<T> where T : KnowledgeBaseFields
{
    ///<inheritdoc cref="KnowledgeBaseFieldsValidator{T}"/>
    protected KnowledgeBaseFieldsValidator()
    {
        RuleFor(b => b.Name).NotEmpty().MaximumLength(100).Matches(@"^[\p{L}\p{N}][\p{L}\p{N} ._-]*$")
                            .WithMessage("Use 1 to 100 letters, digits, spaces, '.', '_' and '-', starting with a letter or digit.");
        RuleFor(b => b.Description).MaximumLength(1000);
        RuleFor(b => b.ConnectionName).NotEmpty().MaximumLength(100).WithMessage("Choose the AI connection whose embedding model makes the vectors.");
        RuleFor(b => b.EmbeddingModel).NotEmpty().MaximumLength(200).WithMessage("Name the embedding model.");
        RuleFor(b => b.Dimensions).InclusiveBetween(16, 8192).When(b => b.Dimensions != null);
        RuleFor(b => b.ChunkSize).InclusiveBetween(KnowledgeChunker.MinChunkSize, KnowledgeChunker.MaxChunkSize);
        RuleFor(b => b.ChunkOverlap).GreaterThanOrEqualTo(0).Must((b, overlap) => overlap <= b.ChunkSize / 2).WithMessage("The overlap may be at most half the chunk size.");
    }
}

/// <summary>Lists the knowledge bases of the current project.</summary>
public record GetKnowledgeBaseListQuery : ListRequest, IListRequestQuery<KnowledgeBaseDto>;

/// <summary>Handles the list.</summary>
public record GetKnowledgeBaseListQueryHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository, IKnowledgeService Knowledge) : IInterceptable, IListQueryHandler<GetKnowledgeBaseListQuery, KnowledgeBaseDto>
{
    /// <inheritdoc/>
    public async Task<ListResponse<KnowledgeBaseDto>> Handle(GetKnowledgeBaseListQuery request, CancellationToken cancellationToken)
    {
        var response = await Repository.GetAllAsync(request, projection: b => new KnowledgeBaseDto
        {
            Id = b.Id,
            Name = b.Name,
            Description = b.Description,
            ConnectionName = b.ConnectionName,
            EmbeddingModel = b.EmbeddingModel,
            Dimensions = b.Dimensions,
            ChunkSize = b.ChunkSize,
            ChunkOverlap = b.ChunkOverlap,
            CreationDate = b.CreationDate ?? default,
        }, cancellationToken: cancellationToken);

        if (response.Data is { Count: > 0 } bases)
        {
            var counts = await Knowledge.CountAsync([.. bases.Select(b => b.Id)], cancellationToken);

            foreach (var item in bases)
                (item.DocumentCount, item.ChunkCount) = counts.GetValueOrDefault(item.Id);
        }

        return response;
    }
}

/// <summary>Creates a knowledge base in the current project.</summary>
public record CreateKnowledgeBaseCommand : KnowledgeBaseFields, ICommand<Guid>;

/// <summary>Creation validations.</summary>
public sealed class CreateKnowledgeBaseCommandValidator : KnowledgeBaseFieldsValidator<CreateKnowledgeBaseCommand>;

/// <summary>Handles creation.</summary>
[Log]
[UserActivityTrack(UserActivity.CreateKnowledgeBase)]
public record CreateKnowledgeBaseCommandHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<CreateKnowledgeBaseCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateKnowledgeBaseCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating a knowledge base.");

        var name = request.Name.Trim().ToLower();

        if (await Repository.AnyAsync(b => b.Name.ToLower() == name, cancellationToken: cancellationToken))
            return Response<Guid>.Error(default, $"There is already a knowledge base named '{request.Name.Trim()}'.");

        var knowledgeBase = new KnowledgeBase { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId };

        request.ApplyTo(knowledgeBase);

        await Repository.AddAsync(knowledgeBase, cancellationToken);

        return Response<Guid>.Success(knowledgeBase.Id);
    }
}

/// <summary>Replaces the settings of a knowledge base.</summary>
public record UpdateKnowledgeBaseCommand : KnowledgeBaseFields, ICommand<Guid>
{
    /// <summary>Id of the base.</summary>
    public Guid Id { get; set; }
}

/// <summary>Update validations.</summary>
public sealed class UpdateKnowledgeBaseCommandValidator : KnowledgeBaseFieldsValidator<UpdateKnowledgeBaseCommand>;

/// <summary>Handles updates.</summary>
[Log]
[UserActivityTrack(UserActivity.UpdateKnowledgeBase)]
public record UpdateKnowledgeBaseCommandHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository, IKnowledgeService Knowledge) : IInterceptable, ICommandHandler<UpdateKnowledgeBaseCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateKnowledgeBaseCommand request, CancellationToken cancellationToken)
    {
        var knowledgeBase = await Repository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (knowledgeBase is null)
            return Response<Guid>.Error(request.Id, "Knowledge base not found.");

        var name = request.Name.Trim().ToLower();

        if (await Repository.AnyAsync(b => b.Id != request.Id && b.Name.ToLower() == name, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, $"There is already a knowledge base named '{request.Name.Trim()}'.");

        var modelChanged = !string.Equals(knowledgeBase.EmbeddingModel, request.EmbeddingModel?.Trim(), StringComparison.Ordinal) || knowledgeBase.Dimensions != request.Dimensions;

        // Vectors of another model cannot be compared with the ones already stored.
        if (modelChanged && (await Knowledge.CountAsync([knowledgeBase.Id], cancellationToken)).GetValueOrDefault(knowledgeBase.Id).Documents > 0)
            return Response<Guid>.Error(request.Id, "The embedding model and the dimensions cannot change while the base has documents. Remove them first, or create another base.");

        request.ApplyTo(knowledgeBase);

        await Repository.UpdateAsync(knowledgeBase, cancellationToken);

        return Response<Guid>.Success(knowledgeBase.Id);
    }
}

/// <summary>Deletes a knowledge base with its documents.</summary>
public record DeleteKnowledgeBaseCommand : ICommand<Guid>
{
    /// <summary>Id of the base.</summary>
    public Guid KnowledgeBaseId { get; set; }
}

/// <summary>Handles deletion.</summary>
[Log]
[UserActivityTrack(UserActivity.DeleteKnowledgeBase)]
public record DeleteKnowledgeBaseCommandHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository) : IInterceptable, ICommandHandler<DeleteKnowledgeBaseCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteKnowledgeBaseCommand request, CancellationToken cancellationToken)
    {
        var knowledgeBase = await Repository.GetByIdAsync(request.KnowledgeBaseId, cancellationToken: cancellationToken);

        if (knowledgeBase is null)
            return Response<Guid>.Error(request.KnowledgeBaseId, "Knowledge base not found.");

        await Repository.DeleteAsync(knowledgeBase, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.KnowledgeBaseId);
    }
}

/// <summary>Lists the documents of a knowledge base.</summary>
public record GetKnowledgeDocumentListQuery : IQuery<List<KnowledgeDocumentDto>>
{
    /// <summary>Id of the base.</summary>
    public Guid KnowledgeBaseId { get; set; }
}

/// <summary>Handles the document list.</summary>
public record GetKnowledgeDocumentListQueryHandler(IMilvaionRepositoryBase<KnowledgeDocument> Repository) : IInterceptable, IQueryHandler<GetKnowledgeDocumentListQuery, List<KnowledgeDocumentDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<KnowledgeDocumentDto>>> Handle(GetKnowledgeDocumentListQuery request, CancellationToken cancellationToken)
    {
        var documents = await Repository.GetAllAsync(condition: d => d.KnowledgeBaseId == request.KnowledgeBaseId, projection: d => new KnowledgeDocumentDto
        {
            Id = d.Id,
            Name = d.Name,
            Source = d.Source == KnowledgeDocumentSource.File ? "file" : d.Source == KnowledgeDocumentSource.Workflow ? "workflow" : "text",
            FileRef = d.FileRef,
            Status = d.Status,
            Error = d.Error,
            ChunkCount = d.ChunkCount,
            CharacterCount = d.CharacterCount,
            CreationDate = d.CreationDate ?? default,
            UpdatedAt = d.LastModificationDate,
        }, cancellationToken: cancellationToken);

        return Response<List<KnowledgeDocumentDto>>.Success([.. documents.OrderByDescending(d => d.CreationDate)]);
    }
}

/// <summary>Adds a document to a knowledge base: a text, or a stored file. It is made searchable in the background.</summary>
public record AddKnowledgeDocumentCommand : ICommand<Guid>
{
    /// <summary>Id of the base.</summary>
    public Guid KnowledgeBaseId { get; set; }

    /// <summary>Name of the document.</summary>
    public string Name { get; set; }

    /// <summary>The text, when no file is given.</summary>
    public string Text { get; set; }

    /// <summary>A milvaion:// ref of an uploaded file.</summary>
    public string FileRef { get; set; }

    /// <summary>Removes the documents with the same name.</summary>
    public bool Replace { get; set; }
}

/// <summary>Document validations.</summary>
public sealed class AddKnowledgeDocumentCommandValidator : AbstractValidator<AddKnowledgeDocumentCommand>
{
    ///<inheritdoc cref="AddKnowledgeDocumentCommandValidator"/>
    public AddKnowledgeDocumentCommandValidator()
    {
        RuleFor(d => d.KnowledgeBaseId).NotEmpty();
        RuleFor(d => d.Name).NotEmpty().MaximumLength(300);
        RuleFor(d => d).Must(d => !string.IsNullOrWhiteSpace(d.Text) || !string.IsNullOrWhiteSpace(d.FileRef)).WithMessage("Give the text, or a file.");
        RuleFor(d => d.Text).MaximumLength(WorkflowKnowledgeNodes.MaxTextLength);
        RuleFor(d => d.FileRef).Must(r => r.StartsWith("milvaion://", StringComparison.Ordinal)).When(d => !string.IsNullOrWhiteSpace(d.FileRef)).WithMessage("Upload the file first; its milvaion:// ref is needed.");
    }
}

/// <summary>Handles adding a document.</summary>
[Log]
[UserActivityTrack(UserActivity.AddKnowledgeDocument)]
public record AddKnowledgeDocumentCommandHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository, IKnowledgeService Knowledge) : IInterceptable, ICommandHandler<AddKnowledgeDocumentCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(AddKnowledgeDocumentCommand request, CancellationToken cancellationToken)
    {
        var knowledgeBase = await Repository.GetByIdAsync(request.KnowledgeBaseId, cancellationToken: cancellationToken);

        if (knowledgeBase is null)
            return Response<Guid>.Error(default, "Knowledge base not found.");

        var hasFile = !string.IsNullOrWhiteSpace(request.FileRef);

        var document = await Knowledge.AddDocumentAsync(knowledgeBase, request.Name, hasFile ? null : request.Text, hasFile ? request.FileRef : null,
                                                        hasFile ? KnowledgeDocumentSource.File : KnowledgeDocumentSource.Text, request.Replace, cancellationToken);

        return Response<Guid>.Success(document.Id);
    }
}

/// <summary>Removes a document from its knowledge base.</summary>
public record DeleteKnowledgeDocumentCommand : ICommand<Guid>
{
    /// <summary>Id of the document.</summary>
    public Guid DocumentId { get; set; }
}

/// <summary>Handles removing a document.</summary>
[Log]
[UserActivityTrack(UserActivity.DeleteKnowledgeDocument)]
public record DeleteKnowledgeDocumentCommandHandler(IMilvaionRepositoryBase<KnowledgeDocument> Repository) : IInterceptable, ICommandHandler<DeleteKnowledgeDocumentCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteKnowledgeDocumentCommand request, CancellationToken cancellationToken)
    {
        var document = await Repository.GetByIdAsync(request.DocumentId, cancellationToken: cancellationToken);

        if (document is null)
            return Response<Guid>.Error(request.DocumentId, "Document not found.");

        await Repository.DeleteAsync(document, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.DocumentId);
    }
}

/// <summary>Searches a knowledge base by meaning, to try it.</summary>
public record SearchKnowledgeBaseQuery : IQuery<List<KnowledgeSearchHit>>
{
    /// <summary>Id of the base.</summary>
    public Guid KnowledgeBaseId { get; set; }

    /// <summary>What to look for.</summary>
    public string Query { get; set; }

    /// <summary>How many chunks to return.</summary>
    public int TopK { get; set; } = 5;

    /// <summary>Lowest similarity of a chunk returned, 0 to 1.</summary>
    public double MinScore { get; set; }
}

/// <summary>Handles a search.</summary>
public record SearchKnowledgeBaseQueryHandler(IMilvaionRepositoryBase<KnowledgeBase> Repository, IKnowledgeService Knowledge, IProjectContext ProjectContext) : IInterceptable, IQueryHandler<SearchKnowledgeBaseQuery, List<KnowledgeSearchHit>>
{
    /// <inheritdoc/>
    public async Task<Response<List<KnowledgeSearchHit>>> Handle(SearchKnowledgeBaseQuery request, CancellationToken cancellationToken)
    {
        var knowledgeBase = await Repository.GetByIdAsync(request.KnowledgeBaseId, cancellationToken: cancellationToken);

        if (knowledgeBase is null)
            return Response<List<KnowledgeSearchHit>>.Error([], "Knowledge base not found.");

        if (string.IsNullOrWhiteSpace(request.Query))
            return Response<List<KnowledgeSearchHit>>.Error([], "Give what to search for.");

        try
        {
            var hits = await Knowledge.SearchAsync(knowledgeBase, request.Query, Math.Clamp(request.TopK, 1, WorkflowKnowledgeNodes.MaxTopK), Math.Clamp(request.MinScore, 0, 1),
                                                   new AiCallContext { Source = AiUsageSource.Knowledge, Operation = "search" }, cancellationToken);

            return Response<List<KnowledgeSearchHit>>.Success(hits);
        }
        catch (Exception ex) when (ex is Milvaion.Ai.AiProviderException or Interfaces.Secrets.SecretResolutionException)
        {
            return Response<List<KnowledgeSearchHit>>.Error([], ex.Message);
        }
        catch (Exception ex) when (ex.GetType().Name == "KnowledgeException")
        {
            return Response<List<KnowledgeSearchHit>>.Error([], ex.Message);
        }
    }
}
