using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.KvDtos;
using Milvaion.Application.KeyValue;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.KeyValue;

/// <summary>
/// Lists the key/value store of the current project. Expired entries are left out.
/// </summary>
public record GetKvEntryListQuery : ListRequest, IListRequestQuery<KvEntryListDto>
{
    /// <summary>Free text search over keys.</summary>
    public string SearchTerm { get; set; }

    /// <summary>Only this namespace; all when empty.</summary>
    public string Namespace { get; set; }
}

/// <summary>
/// One entry with its whole value.
/// </summary>
public record GetKvEntryQuery : IQuery<KvEntryDto>
{
    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }
}

/// <summary>
/// The namespaces of the current project with how many live keys each holds.
/// </summary>
public record GetKvNamespacesQuery : IQuery<List<KvNamespaceDto>>;

/// <summary>
/// A namespace and its size.
/// </summary>
public sealed record KvNamespaceDto(string Namespace, int Count);

/// <summary>
/// Sets a value. With <see cref="ExpectedVersion"/> it writes only if the entry is at that version (0: only if absent).
/// </summary>
public record SetKvEntryCommand : ICommand<KvEntryDto>
{
    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }

    /// <summary>The value: any JSON.</summary>
    public JsonNode Value { get; set; }

    /// <summary>Seconds until the entry expires; null or 0 for no expiry.</summary>
    public long? TtlSeconds { get; set; }

    /// <summary>Write only at this version; 0 means only if there is no entry. Null writes regardless.</summary>
    public long? ExpectedVersion { get; set; }
}

/// <summary>
/// Adds a number to a counter atomically. A missing entry counts from 0.
/// </summary>
public record IncrementKvEntryCommand : ICommand<KvEntryDto>
{
    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }

    /// <summary>What to add; 1 when not given. Negative to subtract.</summary>
    public decimal? By { get; set; }

    /// <summary>Seconds until the entry expires; null keeps the current expiry.</summary>
    public long? TtlSeconds { get; set; }
}

/// <summary>
/// Deletes an entry, optionally only at a version.
/// </summary>
public record DeleteKvEntryCommand : ICommand<KvEntryDto>
{
    /// <summary>Namespace; <c>default</c> when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>The key.</summary>
    public string Key { get; set; }

    /// <summary>Delete only at this version.</summary>
    public long? ExpectedVersion { get; set; }
}

/// <summary>
/// Key validations shared by the commands.
/// </summary>
public static class KvValidation
{
    /// <summary>
    /// Adds the namespace and key rules.
    /// </summary>
    public static void Keys<T>(AbstractValidator<T> validator, Expression<Func<T, string>> ns, Expression<Func<T, string>> key)
    {
        validator.RuleFor(key).NotEmpty().WithMessage("Key is required.")
                              .Must((request, value) => KvRules.IsValid(ns.Compile()(request), value))
                              .WithMessage("A key is 1 to 200 letters, digits, '.', '_', '-', ':', '/' or '@' and starts with a letter or digit; a namespace is 1 to 100 lower-case letters, digits, '.', '-' or '_'.");
    }
}

/// <summary>Validates <see cref="SetKvEntryCommand"/>.</summary>
public sealed class SetKvEntryCommandValidator : AbstractValidator<SetKvEntryCommand>
{
    /// <inheritdoc cref="SetKvEntryCommandValidator"/>
    public SetKvEntryCommandValidator()
    {
        KvValidation.Keys(this, c => c.Namespace, c => c.Key);
        RuleFor(c => c.TtlSeconds).InclusiveBetween(0, KvRules.MaxTtlSeconds).When(c => c.TtlSeconds != null).WithMessage("The time to live must be between 0 and ten years.");
        RuleFor(c => c.ExpectedVersion).GreaterThanOrEqualTo(0).When(c => c.ExpectedVersion != null).WithMessage("The expected version cannot be negative.");
    }
}

/// <summary>Validates <see cref="IncrementKvEntryCommand"/>.</summary>
public sealed class IncrementKvEntryCommandValidator : AbstractValidator<IncrementKvEntryCommand>
{
    /// <inheritdoc cref="IncrementKvEntryCommandValidator"/>
    public IncrementKvEntryCommandValidator()
    {
        KvValidation.Keys(this, c => c.Namespace, c => c.Key);
        RuleFor(c => c.TtlSeconds).InclusiveBetween(0, KvRules.MaxTtlSeconds).When(c => c.TtlSeconds != null).WithMessage("The time to live must be between 0 and ten years.");
    }
}

/// <summary>Validates <see cref="DeleteKvEntryCommand"/>.</summary>
public sealed class DeleteKvEntryCommandValidator : AbstractValidator<DeleteKvEntryCommand>
{
    /// <inheritdoc cref="DeleteKvEntryCommandValidator"/>
    public DeleteKvEntryCommandValidator() => KvValidation.Keys(this, c => c.Namespace, c => c.Key);
}

/// <summary>
/// Who writes: the user or the API key of the request.
/// </summary>
internal static class KvCaller
{
    public static string Name(IHttpContextAccessor accessor) => accessor?.HttpContext?.User?.Identity?.Name ?? GlobalConstant.SystemUsername;

    public static Response<KvEntryDto> ToResponse(KvResult result) => result.Outcome switch
    {
        KvOutcome.Ok => Response<KvEntryDto>.Success(KvEntryDto.From(result.Entry)),
        KvOutcome.VersionConflict => Response<KvEntryDto>.Error(KvEntryDto.From(result.Entry), $"VersionConflict: {result.Message}"),

        // The prefix lets clients (the SDK) tell a missing key from a failure.
        KvOutcome.NotFound => Response<KvEntryDto>.Error(null, $"NotFound: {result.Message}"),
        _ => Response<KvEntryDto>.Error(null, result.Message),
    };
}

/// <summary>
/// Handles the list.
/// </summary>
public class GetKvEntryListQueryHandler(IMilvaionRepositoryBase<KvEntry> repository) : IInterceptable, IListQueryHandler<GetKvEntryListQuery, KvEntryListDto>
{
    /// <inheritdoc/>
    public async Task<ListResponse<KvEntryListDto>> Handle(GetKvEntryListQuery request, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var ns = string.IsNullOrWhiteSpace(request.Namespace) ? null : request.Namespace.Trim().ToLowerInvariant();
        Expression<Func<KvEntry, bool>> predicate;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.ToContainsPattern();

            predicate = e => (e.ExpiresAt == null || e.ExpiresAt > now) && (ns == null || e.Namespace == ns) && EF.Functions.ILike(e.Key, term, MilvaionExtensions.LikeEscapeCharacter);
        }
        else
        {
            predicate = e => (e.ExpiresAt == null || e.ExpiresAt > now) && (ns == null || e.Namespace == ns);
        }

        var response = await repository.GetAllAsync(request, condition: predicate, projection: KvEntryListDto.Projection, cancellationToken: cancellationToken);

        foreach (var item in response.Data ?? [])
            item.ValuePreview = KvRules.Preview(item.ValuePreview);

        return response;
    }
}

/// <summary>
/// Handles <see cref="GetKvEntryQuery"/>.
/// </summary>
public record GetKvEntryQueryHandler(IKvStore Store, IProjectContext ProjectContext) : IInterceptable, IQueryHandler<GetKvEntryQuery, KvEntryDto>
{
    /// <inheritdoc/>
    public async Task<Response<KvEntryDto>> Handle(GetKvEntryQuery request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<KvEntryDto>.Error(null, "Select a project first.");

        return KvCaller.ToResponse(await Store.GetAsync(ProjectContext.ProjectId, request.Namespace, request.Key, cancellationToken));
    }
}

/// <summary>
/// Handles <see cref="GetKvNamespacesQuery"/>.
/// </summary>
public record GetKvNamespacesQueryHandler(IMilvaionRepositoryBase<KvEntry> Repository) : IInterceptable, IQueryHandler<GetKvNamespacesQuery, List<KvNamespaceDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<KvNamespaceDto>>> Handle(GetKvNamespacesQuery request, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var namespaces = await Repository.GetAllAsync(condition: e => e.ExpiresAt == null || e.ExpiresAt > now, projection: e => new KvEntry { Namespace = e.Namespace }, cancellationToken: cancellationToken);

        return Response<List<KvNamespaceDto>>.Success([.. namespaces.GroupBy(e => e.Namespace).Select(g => new KvNamespaceDto(g.Key, g.Count())).OrderBy(n => n.Namespace, StringComparer.Ordinal)]);
    }
}

/// <summary>
/// Handles <see cref="SetKvEntryCommand"/>.
/// </summary>
[UserActivityTrack(UserActivity.SetKvEntry)]
public record SetKvEntryCommandHandler(IKvStore Store, IProjectContext ProjectContext, IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<SetKvEntryCommand, KvEntryDto>
{
    /// <inheritdoc/>
    public async Task<Response<KvEntryDto>> Handle(SetKvEntryCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<KvEntryDto>.Error(null, "Select a project first.");

        var result = await Store.SetAsync(ProjectContext.ProjectId, new KvWrite
        {
            Namespace = request.Namespace,
            Key = request.Key,
            Value = request.Value,
            TtlSeconds = request.TtlSeconds,
            ExpectedVersion = request.ExpectedVersion,
            UpdatedBy = KvCaller.Name(HttpContextAccessor),
        }, cancellationToken);

        return KvCaller.ToResponse(result);
    }
}

/// <summary>
/// Handles <see cref="IncrementKvEntryCommand"/>.
/// </summary>
[UserActivityTrack(UserActivity.SetKvEntry)]
public record IncrementKvEntryCommandHandler(IKvStore Store, IProjectContext ProjectContext, IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<IncrementKvEntryCommand, KvEntryDto>
{
    /// <inheritdoc/>
    public async Task<Response<KvEntryDto>> Handle(IncrementKvEntryCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<KvEntryDto>.Error(null, "Select a project first.");

        var result = await Store.IncrementAsync(ProjectContext.ProjectId, request.Namespace, request.Key, request.By ?? 1, request.TtlSeconds, KvCaller.Name(HttpContextAccessor), cancellationToken);

        return KvCaller.ToResponse(result);
    }
}

/// <summary>
/// Handles <see cref="DeleteKvEntryCommand"/>.
/// </summary>
[UserActivityTrack(UserActivity.DeleteKvEntry)]
public record DeleteKvEntryCommandHandler(IKvStore Store, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<DeleteKvEntryCommand, KvEntryDto>
{
    /// <inheritdoc/>
    public async Task<Response<KvEntryDto>> Handle(DeleteKvEntryCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<KvEntryDto>.Error(null, "Select a project first.");

        return KvCaller.ToResponse(await Store.DeleteAsync(ProjectContext.ProjectId, request.Namespace, request.Key, request.ExpectedVersion, cancellationToken));
    }
}
