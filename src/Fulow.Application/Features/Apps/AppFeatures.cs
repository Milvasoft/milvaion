using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Fulow.Application.Features.Workflows.WorkflowTriggers;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Fulow.Application.Features.Apps;

/// <summary>An app as listed.</summary>
public class AppListDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What it is for.</summary>
    public string Description { get; set; }

    /// <summary>Who may open it.</summary>
    public AppAccess Access { get; set; }

    /// <summary>Whether its address answers.</summary>
    public bool IsPublished { get; set; }

    /// <summary>Number of components.</summary>
    public int ComponentCount { get; set; }

    /// <summary>When it was last published.</summary>
    public DateTime? PublishedAt { get; set; }

    /// <summary>When it was created.</summary>
    public DateTime CreationDate { get; set; }

    /// <summary>When it last changed.</summary>
    public DateTime? LastModificationDate { get; set; }

    /// <summary>The stored components, read for the count.</summary>
    [JsonIgnore]
    public string DefinitionJson { get; set; }
}

/// <summary>An app with its page and settings.</summary>
public class AppDto : AppListDto
{
    /// <summary>The page.</summary>
    public JsonNode Definition { get; set; }

    /// <summary>Roles that may open it when its access is by role.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>Sites that may embed it.</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Who created it.</summary>
    public string CreatorUserName { get; set; }

    /// <summary>Who changed it last.</summary>
    public string LastModifierUserName { get; set; }

    /// <summary>
    /// Path of the address (<c>/a/{token}</c>). Null when it cannot be shown: the app was made before addresses were
    /// kept, or no secret key is configured; a new address shows it.
    /// </summary>
    [LogMasked]
    public string Path { get; set; }

    /// <summary>Reads an app.</summary>
    public static AppDto From(FulowApp app, ISecretCipher cipher = null)
    {
        var definition = AppDefinition.Read(app.Definition);
        var settings = AppSettings.Read(app.Settings);

        return new AppDto
        {
            Id = app.Id,
            Name = app.Name,
            Description = app.Description,
            Access = app.Access,
            IsPublished = app.IsPublished,
            ComponentCount = definition.Components.Count,
            PublishedAt = app.PublishedAt,
            CreationDate = app.CreationDate ?? default,
            LastModificationDate = app.LastModificationDate,
            CreatorUserName = app.CreatorUserName,
            LastModifierUserName = app.LastModifierUserName,
            Definition = definition.ToNode(),
            Roles = settings.Roles,
            AllowedOrigins = settings.AllowedOrigins,
            Path = AppAddress.Read(app, cipher) is { } token ? AppTokenDto.GetPath(token) : null,
        };
    }
}

/// <summary>The token of an app's address, kept encrypted so that the dashboard can show it again.</summary>
public static class AppAddress
{
    /// <summary>Gives the app a token: its hash for finding the app, and the token encrypted when a key is configured.</summary>
    public static void Set(FulowApp app, string token, ISecretCipher cipher)
    {
        app.TokenHash = WorkflowTriggerToken.Hash(token);
        app.TokenCipher = null;
        app.TokenKeyId = null;

        if (cipher?.IsConfigured != true)
            return;

        (app.TokenCipher, app.TokenKeyId) = cipher.Encrypt(token, Context(app.Id));
    }

    /// <summary>The token of the app, or null when it is not kept or no longer decrypts (another key, an old address).</summary>
    public static string Read(FulowApp app, ISecretCipher cipher)
    {
        if (cipher?.IsConfigured != true || string.IsNullOrEmpty(app.TokenCipher))
            return null;

        try
        {
            var token = cipher.Decrypt(app.TokenCipher, app.TokenKeyId, Context(app.Id));

            // Only a token that still opens the app.
            return WorkflowTriggerToken.Hash(token) == app.TokenHash ? token : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string Context(Guid appId) => $"fulow-app-address:{appId}";
}

/// <summary>The address of an app, answered when it is made.</summary>
public class AppTokenDto
{
    /// <summary>Id of the app.</summary>
    public Guid Id { get; set; }

    /// <summary>The token.</summary>
    [LogMasked]
    public string Token { get; set; }

    /// <summary>Path of the app in the UI. It contains the token.</summary>
    [LogMasked]
    public string Path { get; set; }

    /// <summary>Path of the app for a token.</summary>
    public static string GetPath(string token) => $"/a/{token}";
}

/// <summary>The fields of an app.</summary>
public abstract record AppFields
{
    /// <summary>Name, unique in the project.</summary>
    public string Name { get; set; }

    /// <summary>What it is for.</summary>
    public string Description { get; set; }

    /// <summary>The page: <c>{ "components": [...] }</c>.</summary>
    public JsonNode Definition { get; set; }

    /// <summary>Who may open it.</summary>
    public AppAccess Access { get; set; } = AppAccess.Public;

    /// <summary>Roles that may open it when <see cref="Access"/> is Roles.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>Sites that may embed it in a frame. Empty: any site.</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Whether its address answers.</summary>
    public bool IsPublished { get; set; }

    /// <summary>
    /// Checks the page and the settings and writes them to the app. The workflows and jobs the page names must be in the
    /// project.
    /// </summary>
    public async Task<string> ApplyToAsync(FulowApp app, IFulowRepositoryBase<Workflow> workflows, IFulowRepositoryBase<ScheduledJob> jobs, DateTime now, CancellationToken cancellationToken)
    {
        var definition = AppDefinition.Parse(Definition, out var errors);
        var settings = new AppSettings { Roles = Roles, AllowedOrigins = AllowedOrigins }.Check(errors);

        if (Access == AppAccess.Roles && settings.Roles.Count == 0)
            errors.Add("roles: Name at least one role that may open the app.");

        if (errors.Count > 0)
            return string.Join(' ', errors.Take(5));

        var ids = definition.WorkflowIds().ToList();

        if (ids.Count > 0)
        {
            var found = await workflows.GetAllAsync(condition: w => ids.Contains(w.Id), projection: w => new Workflow { Id = w.Id }, cancellationToken: cancellationToken);
            var missing = ids.Except(found.Select(w => w.Id)).ToList();

            if (missing.Count > 0)
                return $"The workflow {missing[0]} is not in this project.";
        }

        var jobIds = definition.JobIds().ToList();

        if (jobIds.Count > 0)
        {
            var found = await jobs.GetAllAsync(condition: j => jobIds.Contains(j.Id), projection: j => new ScheduledJob { Id = j.Id }, cancellationToken: cancellationToken);
            var missing = jobIds.Except(found.Select(j => j.Id)).ToList();

            if (missing.Count > 0)
                return $"The job {missing[0]} is not in this project.";
        }

        if (Access != AppAccess.Roles)
            settings.Roles = [];

        app.Name = Name.Trim();
        app.Description = string.IsNullOrWhiteSpace(Description) ? null : Description.Trim();
        app.Definition = definition.ToJson();
        app.Settings = settings.ToJson();
        app.Access = Access;

        if (IsPublished && !app.IsPublished)
            app.PublishedAt = now;

        app.IsPublished = IsPublished;

        return null;
    }
}

/// <summary>Checks the fields of an app.</summary>
public abstract class AppFieldsValidator<T> : AbstractValidator<T> where T : AppFields
{
    ///<inheritdoc cref="AppFieldsValidator{T}"/>
    protected AppFieldsValidator()
    {
        RuleFor(a => a.Name).NotEmpty().MaximumLength(100).Matches(@"^[\p{L}\p{N}][\p{L}\p{N} ._-]*$")
                            .WithMessage("Use 1 to 100 letters, digits, spaces, '.', '_' and '-', starting with a letter or digit.");
        RuleFor(a => a.Description).MaximumLength(1000);
        RuleFor(a => a.Access).IsInEnum();
    }
}

/// <summary>Lists the apps of the current project.</summary>
public record GetAppListQuery : ListRequest, IListRequestQuery<AppListDto>
{
    /// <summary>Free text search over names.</summary>
    public string SearchTerm { get; set; }
}

/// <summary>Handles the list.</summary>
public record GetAppListQueryHandler(IFulowRepositoryBase<FulowApp> Repository) : IInterceptable, IListQueryHandler<GetAppListQuery, AppListDto>
{
    /// <inheritdoc/>
    public async Task<ListResponse<AppListDto>> Handle(GetAppListQuery request, CancellationToken cancellationToken)
    {
        System.Linq.Expressions.Expression<Func<FulowApp, bool>> condition = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.ToContainsPattern();

            condition = a => EF.Functions.ILike(a.Name, term, FulowExtensions.LikeEscapeCharacter);
        }

        var response = await Repository.GetAllAsync(request, condition: condition, projection: a => new AppListDto
        {
            Id = a.Id,
            Name = a.Name,
            Description = a.Description,
            Access = a.Access,
            IsPublished = a.IsPublished,
            PublishedAt = a.PublishedAt,
            CreationDate = a.CreationDate ?? default,
            LastModificationDate = a.LastModificationDate,
            DefinitionJson = a.Definition,
        }, cancellationToken: cancellationToken);

        foreach (var item in response.Data ?? [])
        {
            item.ComponentCount = AppDefinition.Read(item.DefinitionJson).Components.Count;
            item.DefinitionJson = null;
        }

        return response;
    }
}

/// <summary>One app with its page.</summary>
public record GetAppQuery : IQuery<AppDto>
{
    /// <summary>Id of the app.</summary>
    public Guid AppId { get; set; }
}

/// <summary>Handles reading one app.</summary>
public record GetAppQueryHandler(IFulowRepositoryBase<FulowApp> Repository, ISecretCipher Cipher) : IInterceptable, IQueryHandler<GetAppQuery, AppDto>
{
    /// <inheritdoc/>
    public async Task<Response<AppDto>> Handle(GetAppQuery request, CancellationToken cancellationToken)
    {
        var app = await Repository.GetByIdAsync(request.AppId, cancellationToken: cancellationToken);

        return app is null ? Response<AppDto>.Error(null, "App not found.") : Response<AppDto>.Success(AppDto.From(app, Cipher));
    }
}

/// <summary>Creates an app. Answers its address once.</summary>
public record CreateAppCommand : AppFields, ICommand<AppTokenDto>;

/// <summary>Creation validations.</summary>
public sealed class CreateAppCommandValidator : AppFieldsValidator<CreateAppCommand>;

/// <summary>Handles creation.</summary>
[Log]
public record CreateAppCommandHandler(IFulowRepositoryBase<FulowApp> Repository, IFulowRepositoryBase<Workflow> Workflows, IFulowRepositoryBase<ScheduledJob> Jobs, IProjectContext ProjectContext, ISecretCipher Cipher) : IInterceptable, ICommandHandler<CreateAppCommand, AppTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<AppTokenDto>> Handle(CreateAppCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<AppTokenDto>.Error(null, "Select a project before creating an app.");

        var name = request.Name.Trim().ToLower();

        if (await Repository.AnyAsync(a => a.Name.ToLower() == name, cancellationToken: cancellationToken))
            return Response<AppTokenDto>.Error(null, $"There is already an app named '{request.Name.Trim()}'.");

        var token = WorkflowTriggerToken.Create();
        var app = new FulowApp { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId };

        AppAddress.Set(app, token, Cipher);

        var error = await request.ApplyToAsync(app, Workflows, Jobs, DateTime.UtcNow, cancellationToken);

        if (error != null)
            return Response<AppTokenDto>.Error(null, error);

        await Repository.AddAsync(app, cancellationToken);

        return Response<AppTokenDto>.Success(new AppTokenDto { Id = app.Id, Token = token, Path = AppTokenDto.GetPath(token) });
    }
}

/// <summary>Replaces the page and settings of an app.</summary>
public record UpdateAppCommand : AppFields, ICommand<Guid>
{
    /// <summary>Id of the app.</summary>
    public Guid Id { get; set; }
}

/// <summary>Update validations.</summary>
public sealed class UpdateAppCommandValidator : AppFieldsValidator<UpdateAppCommand>;

/// <summary>Handles updates.</summary>
[Log]
public record UpdateAppCommandHandler(IFulowRepositoryBase<FulowApp> Repository, IFulowRepositoryBase<Workflow> Workflows, IFulowRepositoryBase<ScheduledJob> Jobs) : IInterceptable, ICommandHandler<UpdateAppCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateAppCommand request, CancellationToken cancellationToken)
    {
        var app = await Repository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (app is null)
            return Response<Guid>.Error(request.Id, "App not found.");

        var name = request.Name.Trim().ToLower();

        if (await Repository.AnyAsync(a => a.Id != request.Id && a.Name.ToLower() == name, cancellationToken: cancellationToken))
            return Response<Guid>.Error(request.Id, $"There is already an app named '{request.Name.Trim()}'.");

        var error = await request.ApplyToAsync(app, Workflows, Jobs, DateTime.UtcNow, cancellationToken);

        if (error != null)
            return Response<Guid>.Error(request.Id, error);

        await Repository.UpdateAsync(app, cancellationToken);

        return Response<Guid>.Success(app.Id);
    }
}

/// <summary>Makes a new address for an app; the old one stops answering. Answers it once.</summary>
public record RotateAppTokenCommand : ICommand<AppTokenDto>
{
    /// <summary>Id of the app.</summary>
    public Guid AppId { get; set; }
}

/// <summary>Handles rotation.</summary>
[Log]
public record RotateAppTokenCommandHandler(IFulowRepositoryBase<FulowApp> Repository, ISecretCipher Cipher) : IInterceptable, ICommandHandler<RotateAppTokenCommand, AppTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<AppTokenDto>> Handle(RotateAppTokenCommand request, CancellationToken cancellationToken)
    {
        var app = await Repository.GetByIdAsync(request.AppId, cancellationToken: cancellationToken);

        if (app is null)
            return Response<AppTokenDto>.Error(null, "App not found.");

        var token = WorkflowTriggerToken.Create();

        AppAddress.Set(app, token, Cipher);

        await Repository.UpdateAsync(app, cancellationToken);

        return Response<AppTokenDto>.Success(new AppTokenDto { Id = app.Id, Token = token, Path = AppTokenDto.GetPath(token) });
    }
}

/// <summary>Deletes an app.</summary>
public record DeleteAppCommand : ICommand<Guid>
{
    /// <summary>Id of the app.</summary>
    public Guid AppId { get; set; }
}

/// <summary>Handles deletion.</summary>
[Log]
public record DeleteAppCommandHandler(IFulowRepositoryBase<FulowApp> Repository) : IInterceptable, ICommandHandler<DeleteAppCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAppCommand request, CancellationToken cancellationToken)
    {
        var app = await Repository.GetByIdAsync(request.AppId, cancellationToken: cancellationToken);

        if (app is null)
            return Response<Guid>.Error(request.AppId, "App not found.");

        await Repository.DeleteAsync(app, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.AppId);
    }
}
