using Microsoft.AspNetCore.Http;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Importing;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;

namespace Milvaion.Application.Features.Imports;

/// <summary>
/// The files of an import and the choices that shape it.
/// </summary>
public abstract record ImportRequest
{
    /// <summary>The tool the files come from.</summary>
    public ImportSource Source { get; set; }

    /// <summary>The files, as text. Up to 200 files and 5 MB together.</summary>
    public List<ImportFile> Files { get; set; } = [];

    /// <summary>Workers to map jobs to, the default time zone and the crontab format.</summary>
    public ImportOptions Options { get; set; } = new();
}

/// <summary>
/// The plan of an import: what would be created, what needs attention and what cannot be imported. Changes nothing.
/// </summary>
public record PlanImportCommand : ImportRequest, ICommand<ImportPlan>;

/// <summary>
/// Creates the selected items of an import in the current project.
/// </summary>
public record ApplyImportCommand : ImportRequest, ICommand<ImportReport>
{
    /// <summary>Keys of the plan items to create; all items when empty. The items they depend on are created too.</summary>
    public List<string> Keys { get; set; } = [];
}

/// <summary>
/// The files an import generates (job stubs, Command and SQL worker configuration) as a zip.
/// </summary>
public record GetImportFilesCommand : ImportRequest, ICommand<ImportFilesDto>;

/// <summary>
/// The jobs and workflows earlier imports created in the current project.
/// </summary>
public record GetImportedItemsQuery : IQuery<List<ImportedItemDto>>
{
    /// <summary>Only items of this source (n8n, kestra, …); all when empty.</summary>
    public string Source { get; set; }
}

/// <summary>
/// A zip of generated files.
/// </summary>
public sealed class ImportFilesDto
{
    /// <summary>Name to save the zip under.</summary>
    public string FileName { get; set; }

    /// <summary>The zip, base64.</summary>
    public string Content { get; set; }

    /// <summary>The files in it.</summary>
    public List<string> Files { get; set; } = [];
}

/// <summary>
/// Plans an import.
/// </summary>
public record PlanImportCommandHandler(IImportStore ImportStore, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<PlanImportCommand, ImportPlan>
{
    /// <inheritdoc/>
    public async Task<Response<ImportPlan>> Handle(PlanImportCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var environment = await ImportStore.LoadEnvironmentAsync(request.Source, cancellationToken);

            return Response<ImportPlan>.Success(ImportPlanner.Plan(request.Source, request.Files, request.Options, environment));
        }
        catch (ImportException ex)
        {
            return Response<ImportPlan>.Error(null, Localizer.Translate(ex));
        }
    }
}

/// <summary>
/// Plans an import again with the current state of the project, then applies the selected items.
/// </summary>
/// <remarks>
/// No [Log]: the log interceptor writes the request, and the files may hold credentials.
/// </remarks>
[UserActivityTrack(UserActivity.ApplyImport)]
public record ApplyImportCommandHandler(IImportStore ImportStore, IHttpContextAccessor HttpContextAccessor, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<ApplyImportCommand, ImportReport>
{
    /// <inheritdoc/>
    public async Task<Response<ImportReport>> Handle(ApplyImportCommand request, CancellationToken cancellationToken)
    {
        ImportPlan plan;

        try
        {
            var environment = await ImportStore.LoadEnvironmentAsync(request.Source, cancellationToken);

            plan = ImportPlanner.Plan(request.Source, request.Files, request.Options, environment);
        }
        catch (ImportException ex)
        {
            return Response<ImportReport>.Error(null, Localizer.Translate(ex));
        }

        var unknown = (request.Keys ?? []).Where(k => plan.Items.All(i => i.Key != k)).ToList();

        if (unknown.Count > 0)
            return Response<ImportReport>.Error(null, Localizer.Translate(ImportMessages.UnknownItems, string.Join(", ", unknown.Take(5).Select(k => $"'{k}'"))));

        var keys = request.Keys is { Count: > 0 } ? request.Keys : [.. plan.Items.Select(i => i.Key)];
        var selected = plan.Items.Where(i => keys.Contains(i.Key) || i.Status != ImportItemStatus.Unsupported && plan.Items.Any(s => keys.Contains(s.Key) && s.DependsOn.Contains(i.Key))).ToList();

        var missing = MissingPermissions(selected);

        if (missing.Count > 0)
            return Response<ImportReport>.Error(null, Localizer.Translate(ImportMessages.MissingPermissions, string.Join(", ", missing.Select(m => $"'{m}'"))));

        try
        {
            return Response<ImportReport>.Success(await ImportStore.ApplyAsync(plan, keys, cancellationToken));
        }
        catch (ImportException ex)
        {
            return Response<ImportReport>.Error(null, Localizer.Translate(ex));
        }
    }

    /// <summary>
    /// An import creates jobs, workflows and webhook triggers, so it needs what creating them by hand needs.
    /// </summary>
    private List<string> MissingPermissions(List<ImportPlanItem> items)
    {
        var needed = new HashSet<string>(StringComparer.Ordinal);
        var applied = items.Where(i => i.Action is ImportAction.Create or ImportAction.Update).ToList();

        if (applied.Any(i => i.Job != null || i.Workflow?.Jobs.Count > 0 || i.Workflow?.Children.Any(c => c.Jobs.Count > 0) == true))
            needed.Add(PermissionCatalog.ScheduledJobManagement.Create);

        if (applied.Any(i => i.Action == ImportAction.Update && i.Job != null))
            needed.Add(PermissionCatalog.ScheduledJobManagement.Update);

        if (applied.Any(i => i.Workflow != null))
            needed.Add(PermissionCatalog.WorkflowManagement.Create);

        if (applied.Any(i => i.Action == ImportAction.Update && i.Workflow != null))
            needed.Add(PermissionCatalog.WorkflowManagement.Update);

        if (applied.Any(i => i.Workflow?.Triggers.Count > 0))
            needed.Add(PermissionCatalog.WorkflowManagement.Trigger);

        return [.. needed.Where(p => !HttpContextAccessor.CallerHolds(p)).Order()];
    }
}

/// <summary>
/// Builds the zip of generated files.
/// </summary>
public record GetImportFilesCommandHandler(IImportStore ImportStore, IMilvaLocalizer Localizer) : IInterceptable, ICommandHandler<GetImportFilesCommand, ImportFilesDto>
{
    /// <inheritdoc/>
    public async Task<Response<ImportFilesDto>> Handle(GetImportFilesCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var environment = await ImportStore.LoadEnvironmentAsync(request.Source, cancellationToken);
            var plan = ImportPlanner.Plan(request.Source, request.Files, request.Options, environment);

            if (plan.Files.Count == 0)
                return Response<ImportFilesDto>.Error(null, Localizer.Translate(ImportMessages.NoGeneratedFiles));

            return Response<ImportFilesDto>.Success(new ImportFilesDto
            {
                FileName = $"milvaion-import-{ImportNames.SourceName(request.Source)}.zip",
                Content = Convert.ToBase64String(StubGenerator.Zip(plan.Files)),
                Files = [.. plan.Files.Select(f => f.Path)],
            });
        }
        catch (ImportException ex)
        {
            return Response<ImportFilesDto>.Error(null, Localizer.Translate(ex));
        }
    }
}

/// <summary>
/// Lists imported items.
/// </summary>
public record GetImportedItemsQueryHandler(IImportStore ImportStore) : IInterceptable, IQueryHandler<GetImportedItemsQuery, List<ImportedItemDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ImportedItemDto>>> Handle(GetImportedItemsQuery request, CancellationToken cancellationToken)
        => Response<List<ImportedItemDto>>.Success(await ImportStore.ListAsync(request.Source, cancellationToken));
}

/// <summary>
/// Import messages in the language of the request.
/// </summary>
public static class ImportLocalization
{
    /// <summary>
    /// The message of a key with its values, translated; English when the resources lack the key.
    /// </summary>
    public static string Translate(this IMilvaLocalizer localizer, string key, params object[] args)
    {
        var text = localizer?[key, args]?.ToString();

        return string.IsNullOrWhiteSpace(text) || text == key ? ImportMessages.Format(key, args) : text;
    }

    /// <summary>
    /// The message of an import error, translated.
    /// </summary>
    public static string Translate(this IMilvaLocalizer localizer, ImportException exception) => localizer.Translate(exception.Key, exception.Args);
}
