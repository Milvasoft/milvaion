using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Features.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.Connectors;

/// <summary>
/// The fields of a connection that can be set on create and changed later.
/// </summary>
public abstract record ConnectorConnectionFields
{
    internal const string MissingPermissionMessage = $"The '{AiConnectionSecretAccess.RequiredPermission}' permission is required to create a connector connection or to change its address, authentication, settings or secrets.";

    /// <summary>What the connection is for.</summary>
    public string Description { get; set; }

    /// <summary>Where requests go. Empty uses the address of a built-in connector.</summary>
    public string BaseUrl { get; set; }

    /// <summary>Key of the authentication scheme.</summary>
    public string Auth { get; set; }

    /// <summary>Settings by name.</summary>
    public Dictionary<string, string> Settings { get; set; } = [];

    /// <summary>Names of project secrets by slot.</summary>
    public Dictionary<string, string> Secrets { get; set; } = [];

    /// <summary>Whether the connection can be used.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// Writes the fields to <paramref name="connection"/>. An imported connector's address is copied, so that a later
    /// version of it cannot move the secrets.
    /// </summary>
    internal void ApplyTo(ConnectorConnection connection, ConnectorDefinition connector, bool isBuiltIn)
    {
        connection.Description = NullIfBlank(Description);
        connection.BaseUrl = NullIfBlank(BaseUrl) ?? (isBuiltIn ? null : NullIfBlank(connector.BaseUrl));
        connection.Auth = NullIfBlank(Auth);
        connection.Settings = Clean(Settings);
        connection.Secrets = Clean(Secrets).ToDictionary(s => s.Key, s => s.Value.ToLowerInvariant());
        connection.IsEnabled = IsEnabled;
    }

    private static Dictionary<string, string> Clean(Dictionary<string, string> values) => (values ?? []).Where(v => !string.IsNullOrWhiteSpace(v.Value)).ToDictionary(v => v.Key, v => v.Value.Trim());

    private static string NullIfBlank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

/// <summary>
/// Validations shared by create and update.
/// </summary>
public abstract class ConnectorConnectionFieldsValidator<T> : AbstractValidator<T> where T : ConnectorConnectionFields
{
    ///<inheritdoc cref="ConnectorConnectionFieldsValidator{T}"/>
    protected ConnectorConnectionFieldsValidator()
    {
        RuleFor(c => c.Description).MaximumLength(500).WithMessage("Description must be at most 500 characters.");
        RuleFor(c => c.BaseUrl).MaximumLength(500).WithMessage("Base URL must be at most 500 characters.");
        RuleFor(c => c.Settings).Must(s => s == null || s.Count <= 50).WithMessage("There are too many settings.");
        RuleFor(c => c.Secrets).Must(s => s == null || (s.Count <= 20 && s.Values.All(v => string.IsNullOrWhiteSpace(v) || SecretRules.NamePattern().IsMatch(v.Trim()))))
                               .WithMessage("A secret name is not valid. Write the name of a secret, not the value itself.");
    }
}

/// <summary>
/// Finds connectors and checks connections.
/// </summary>
internal static class ConnectorConnectionChecks
{
    private static readonly Expression<Func<Connector, Connector>> _row = c => new Connector { Id = c.Id, Key = c.Key, Name = c.Name, Version = c.Version, Definition = c.Definition };

    /// <summary>
    /// The newest version of a connector of the current project, built-in or imported.
    /// </summary>
    public static async Task<(ConnectorDefinition Definition, bool IsBuiltIn)> FindNewestAsync(this IMilvaionRepositoryBase<Connector> repository, string key, CancellationToken cancellationToken)
    {
        if (BuiltInConnectors.Find(key) is { } builtIn)
            return (builtIn, true);

        var rows = await repository.GetAllAsync(condition: c => c.Key == key, projection: _row, cancellationToken: cancellationToken);

        return (rows.MaxBy(c => c.Version) is { } newest ? ConnectorConnectionRules.Read(newest) : null, false);
    }

    /// <summary>
    /// The problem of a connection, or null. A secret must belong to the current project.
    /// </summary>
    public static async Task<string> CheckAsync(this IMilvaionRepositoryBase<ProjectSecret> secretRepository, ConnectorDefinition connector, ConnectorConnection connection, CancellationToken cancellationToken)
    {
        if (ConnectorConnectionRules.Check(connector, connection) is { } problem)
            return problem;

        foreach (var name in connection.Secrets.Values)
        {
            if (!await secretRepository.HasSecretAsync(name, cancellationToken))
                return $"This project has no secret named '{name}'. Create it on the Secrets page first.";
        }

        return null;
    }

    /// <summary>
    /// Whether the change sends another secret, or sends it elsewhere.
    /// </summary>
    public static bool ChangesSecretTarget(ConnectorConnection before, ConnectorConnection after) => before.BaseUrl != after.BaseUrl || before.Auth != after.Auth || Differs(before.Settings, after.Settings) || Differs(before.Secrets, after.Secrets);

    private static bool Differs(Dictionary<string, string> a, Dictionary<string, string> b) => (a ?? []).Count != (b ?? []).Count || (a ?? []).Any(p => (b ?? []).GetValueOrDefault(p.Key) != p.Value);
}

/// <summary>
/// Creates a connection in the current project. Needs <see cref="AiConnectionSecretAccess.RequiredPermission"/> too.
/// </summary>
public record CreateConnectorConnectionCommand : ConnectorConnectionFields, ICommand<Guid>
{
    /// <summary>Name jobs use: letters, digits, dot, dash, underscore. Case-insensitive.</summary>
    public string Name { get; set; }

    /// <summary>Key of the connector.</summary>
    public string ConnectorKey { get; set; }
}

/// <summary>
/// Connection creation validations.
/// </summary>
public sealed class CreateConnectorConnectionCommandValidator : ConnectorConnectionFieldsValidator<CreateConnectorConnectionCommand>
{
    ///<inheritdoc cref="CreateConnectorConnectionCommandValidator"/>
    public CreateConnectorConnectionCommandValidator()
    {
        RuleFor(c => c.ConnectorKey).NotEmpty().WithMessage("Connector is required.");
        RuleFor(c => c.Name).NotEmpty().WithMessage("Name is required.")
                            .Must(n => SecretRules.NamePattern().IsMatch(n ?? string.Empty))
                            .WithMessage("Name may contain letters, digits, '.', '-' and '_', must start with a letter or digit and be at most 100 characters.");
    }
}

/// <summary>
/// Handles connection creation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateConnectorConnection, RecordRequest = false)]
public record CreateConnectorConnectionCommandHandler(IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository,
                                                      IMilvaionRepositoryBase<Connector> ConnectorRepository,
                                                      IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                      IProjectContext ProjectContext,
                                                      IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<CreateConnectorConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateConnectorConnectionCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CanChooseSecretTarget())
            return Response<Guid>.Error(default, ConnectorConnectionFields.MissingPermissionMessage);

        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating a connection.");

        var name = request.Name.Trim().ToLowerInvariant();

        if (await ConnectionRepository.GetFirstOrDefaultAsync(c => c.Name == name, projection: c => new ConnectorConnection { Id = c.Id }, cancellationToken: cancellationToken) is not null)
            return Response<Guid>.Error(default, $"A connector connection named '{name}' already exists in this project.");

        var (connector, isBuiltIn) = await ConnectorRepository.FindNewestAsync(request.ConnectorKey, cancellationToken);

        if (connector is null)
            return Response<Guid>.Error(default, "Connector not found.");

        var connection = new ConnectorConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId, Name = name, ConnectorKey = connector.Key };

        request.ApplyTo(connection, connector, isBuiltIn);

        if (await SecretRepository.CheckAsync(connector, connection, cancellationToken) is { } problem)
            return Response<Guid>.Error(default, problem);

        await ConnectionRepository.AddAsync(connection, cancellationToken);

        return Response<Guid>.Success(connection.Id);
    }
}

/// <summary>
/// Replaces the settings of a connection. Its name and connector cannot change. Changing anything that decides which
/// secret goes where needs <see cref="AiConnectionSecretAccess.RequiredPermission"/> too.
/// </summary>
public record UpdateConnectorConnectionCommand : ConnectorConnectionFields, ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Connection update validations.
/// </summary>
public sealed class UpdateConnectorConnectionCommandValidator : ConnectorConnectionFieldsValidator<UpdateConnectorConnectionCommand>
{
    ///<inheritdoc cref="UpdateConnectorConnectionCommandValidator"/>
    public UpdateConnectorConnectionCommandValidator() => RuleFor(c => c.Id).NotEmpty().WithMessage("Connection id is required.");
}

/// <summary>
/// Handles connection updates.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateConnectorConnection, RecordRequest = false)]
public record UpdateConnectorConnectionCommandHandler(IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository,
                                                      IMilvaionRepositoryBase<Connector> ConnectorRepository,
                                                      IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                      IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<UpdateConnectorConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateConnectorConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(request.Id, "Connection not found.");

        var (connector, isBuiltIn) = await ConnectorRepository.FindNewestAsync(connection.ConnectorKey, cancellationToken);

        if (connector is null)
            return Response<Guid>.Error(request.Id, "Connector not found.");

        // Checked on a copy: the loaded row is tracked, and must not be saved when the change is refused.
        var changed = new ConnectorConnection();

        request.ApplyTo(changed, connector, isBuiltIn);

        // Before anything else, so the answer does not tell which secrets exist.
        if (ConnectorConnectionChecks.ChangesSecretTarget(connection, changed) && !HttpContextAccessor.CanChooseSecretTarget())
            return Response<Guid>.Error(request.Id, ConnectorConnectionFields.MissingPermissionMessage);

        if (await SecretRepository.CheckAsync(connector, changed, cancellationToken) is { } problem)
            return Response<Guid>.Error(request.Id, problem);

        request.ApplyTo(connection, connector, isBuiltIn);

        await ConnectionRepository.UpdateAsync(connection, cancellationToken);

        return Response<Guid>.Success(connection.Id);
    }
}

/// <summary>
/// Deletes a connection. The secrets it names stay.
/// </summary>
public record DeleteConnectorConnectionCommand : ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }
}

/// <summary>
/// Handles connection deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteConnectorConnection)]
public record DeleteConnectorConnectionCommandHandler(IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository) : IInterceptable, ICommandHandler<DeleteConnectorConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteConnectorConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(request.ConnectionId, "Connection not found.");

        await ConnectionRepository.DeleteAsync(connection, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.ConnectionId);
    }
}
