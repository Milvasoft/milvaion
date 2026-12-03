using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Ai.Connections;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json;

namespace Milvaion.Application.Features.Connectors;

/// <summary>
/// Imports an OpenAPI 3 document as a connector of the current project. An import under a key that exists adds a version.
/// Needs <see cref="AiConnectionSecretAccess.RequiredPermission"/> too, since the actions decide how the secrets of the
/// connector's connections are sent.
/// </summary>
public record ImportConnectorCommand : ICommand<int>
{
    /// <summary>Key of the connector.</summary>
    public string Key { get; set; }

    /// <summary>Name of the connector. The title of the document when empty.</summary>
    public string Name { get; set; }

    /// <summary>The document, JSON or YAML. Either this or <see cref="Url"/>.</summary>
    public string Document { get; set; }

    /// <summary>Public address of the document.</summary>
    public string Url { get; set; }
}

/// <summary>
/// Import validations.
/// </summary>
public sealed class ImportConnectorCommandValidator : AbstractValidator<ImportConnectorCommand>
{
    ///<inheritdoc cref="ImportConnectorCommandValidator"/>
    public ImportConnectorCommandValidator()
    {
        RuleFor(c => c.Key).Must(OpenApiImporter.IsValidKey).WithMessage("The key may contain lower case letters, digits, '.', '-' and '_', and cannot be that of a built-in connector.");
        RuleFor(c => c).Must(c => string.IsNullOrWhiteSpace(c.Document) != string.IsNullOrWhiteSpace(c.Url)).WithMessage("Upload a document or give its address, not both.");
        RuleFor(c => c.Url).MaximumLength(2000).WithMessage("The address is too long.");
        RuleFor(c => c.Name).MaximumLength(200).WithMessage("The name must be at most 200 characters.");
    }
}

/// <summary>
/// Handles the import. Returns the version created.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.ImportConnector)]
public record ImportConnectorCommandHandler(IMilvaionRepositoryBase<Connector> ConnectorRepository,
                                            IConnectorDocumentFetcher DocumentFetcher,
                                            IProjectContext ProjectContext,
                                            IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<ImportConnectorCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(ImportConnectorCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CanChooseSecretTarget())
            return Response<int>.Error(default, $"The '{AiConnectionSecretAccess.RequiredPermission}' permission is required to import a connector.");

        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<int>.Error(default, "Select a project before importing a connector.");

        ConnectorDefinition definition;

        try
        {
            var document = string.IsNullOrWhiteSpace(request.Url) ? request.Document : await DocumentFetcher.FetchAsync(request.Url.Trim(), cancellationToken);

            definition = OpenApiImporter.Import(document, request.Key, request.Name);
        }
        catch (OpenApiImportException ex)
        {
            return Response<int>.Error(default, ex.Message);
        }

        var versions = await ConnectorRepository.GetAllAsync(condition: c => c.Key == request.Key, projection: c => new Connector { Id = c.Id, Version = c.Version }, cancellationToken: cancellationToken);

        definition.Version = versions.Select(v => v.Version).DefaultIfEmpty().Max() + 1;

        await ConnectorRepository.AddAsync(new Connector
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectContext.ProjectId,
            Key = definition.Key,
            Name = definition.Name,
            Version = definition.Version,
            Definition = JsonSerializer.Serialize(definition, ConnectorDefinition.JsonOptions)
        }, cancellationToken);

        return Response<int>.Success(definition.Version);
    }
}

/// <summary>
/// Deletes every version of an imported connector. Refused while a connection uses it.
/// </summary>
public record DeleteConnectorCommand : ICommand<string>
{
    /// <summary>Key of the connector.</summary>
    public string Key { get; set; }
}

/// <summary>
/// Handles connector deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteConnector)]
public record DeleteConnectorCommandHandler(IMilvaionRepositoryBase<Connector> ConnectorRepository, IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository) : IInterceptable, ICommandHandler<DeleteConnectorCommand, string>
{
    /// <inheritdoc/>
    public async Task<Response<string>> Handle(DeleteConnectorCommand request, CancellationToken cancellationToken)
    {
        var rows = await ConnectorRepository.GetAllAsync(condition: c => c.Key == request.Key, projection: c => new Connector { Id = c.Id, Key = c.Key }, cancellationToken: cancellationToken);

        if (rows.Count == 0)
            return Response<string>.Error(request.Key, "Connector not found. Built-in connectors cannot be deleted.");

        if (await ConnectionRepository.GetFirstOrDefaultAsync(c => c.ConnectorKey == request.Key, projection: c => new ConnectorConnection { Id = c.Id }, cancellationToken: cancellationToken) is not null)
            return Response<string>.Error(request.Key, "Connections use this connector. Delete them first.");

        await ConnectorRepository.BulkDeleteAsync([.. rows], cancellationToken: cancellationToken);

        return Response<string>.Success(request.Key);
    }
}
